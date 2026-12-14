using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 取り消しで本番から外れたファイルを見つけ、残す・消す（LeftFiles）。
    /// 置き場所はエンジンが作る形（〇〇.left_日時\本番と同じ形 と、一覧 〇〇.left_日時.txt）を、偽物のファイルシステムに直接置く。
    /// </summary>
    public class LeftFilesTests : IDisposable
    {
        private const string Root = @"D:\Backup\v1.2.0";
        private const string Target = @"D:\App";

        private readonly TempConfigFiles _configFiles = new TempConfigFiles();
        private readonly AppConfig _config;
        private readonly MockFileSystem _fs = new MockFileSystem();
        private readonly LeftFiles _leftFiles;

        public LeftFilesTests()
        {
            _config = _configFiles.LoadConfig();
            _leftFiles = new LeftFiles(_config, _fs);
        }

        public void Dispose() => _configFiles.Dispose();

        private static readonly string Id = FileTransferEngine.SnapshotName(Target);

        /// <summary>取り消し用の計画の行（Root から Target へ戻す）</summary>
        private static TransferTask RestoreTask(string target = Target) =>
            new TransferTask { Action = TransferAction.Restore, Source = Root, Destination = target, Mode = TransferMode.RestoreReplace };

        /// <summary>
        /// エンジンが作る形の置き場所を置く。lines は一覧の2行目から（null なら一覧を書かない＝取り消しの途中で落ちた）。
        /// </summary>
        private string MakeLeft(string name, string[] files, string[] lines, string target = Target)
        {
            string folder = Path.Combine(Root, FileTransferEngine.SnapshotName(target) + name);
            foreach (string file in files) _fs.AddFile(Path.Combine(folder, file), new MockFileData(file));
            if (lines != null)
                _fs.File.WriteAllLines(folder + LeftFiles.ListSuffix, new[] { LeftFiles.TargetMark + "\t" + target }.Concat(lines));
            return folder;
        }

        [Fact]
        public void 置き場所を探す_作りかけと片付けの途中は除き_同じものは1回だけ()
        {
            string left = MakeLeft(".left_20261213093000", new[] { "a.log" }, new[] { "add\ta.log" });
            string rolledBack = MakeLeft(".rolledback_20261213100000", new[] { "b.log" }, null);
            MakeLeft(".left_20261213110000.tmp", new[] { "c.log" }, null);
            MakeLeft(".left_20261213120000.deleting", new[] { "d.log" }, null);

            // 同じ本番の行が2つの計画にあっても（取り消して、もう一度配置して、また取り消した）、1回だけ
            List<LeftFolder> found = _leftFiles.Find(new[] { RestoreTask(), RestoreTask() });

            Assert.Equal(new[] { left, rolledBack }, found.Select(f => f.Folder));
            Assert.All(found, f => Assert.Equal(Target, f.Target));
        }

        [Fact]
        public void 一覧を出す_種類と元の場所と今の置き場所_一覧がなければunknown()
        {
            MakeLeft(".left_20261213093000", new[] { @"Logs\a.log", "settings.ini" }, new[] { @"add	Logs\a.log", "modify\tsettings.ini" });
            MakeLeft(".rolledback_20261213100000", new[] { "b.log" }, null);
            List<LeftFolder> found = _leftFiles.Find(new[] { RestoreTask() });
            Messages msg = _config.Msg;

            List<string> lines = found.SelectMany(f => _leftFiles.Describe(f, msg)).ToList();

            Assert.Equal(3, lines.Count);
            Assert.StartsWith(msg.Transfer.LeftFileAdded + ": " + @"D:\App\Logs\a.log", lines[0]);
            Assert.Contains(Path.Combine(found[0].Folder, @"Logs\a.log"), lines[0]);
            Assert.StartsWith(msg.Transfer.LeftFileChanged + ": " + @"D:\App\settings.ini", lines[1]);
            Assert.StartsWith(msg.Transfer.LeftFileUnknown + ": " + @"D:\App\b.log", lines[2]);
        }

        [Fact]
        public void 残す_英数字12桁のフォルダに本番と同じ形で移り_元の場所を書き_置き場所は消える()
        {
            string left = MakeLeft(".left_20261213093000", new[] { @"Logs\a.log", "order.csv" }, new[] { @"add	Logs\a.log", "add\torder.csv" });
            MakeLeft(".left_20261213093000.tmp", new[] { "x.log" }, null); // 前に落ちた作りかけ
            string destination = _leftFiles.NewDestination(new DateTime(2026, 12, 13, 9, 30, 0));

            Assert.Equal(2, _leftFiles.Keep(_leftFiles.Find(new[] { RestoreTask() }), destination, _config.Msg));

            Assert.Equal(@"Logs\a.log", _fs.File.ReadAllText(Path.Combine(destination, Id, @"Logs\a.log")));
            Assert.Equal("order.csv", _fs.File.ReadAllText(Path.Combine(destination, Id, "order.csv")));
            Assert.Equal(new[] { _config.Msg.Profile.LeftFilesNoteHeader, Target }, _fs.File.ReadAllLines(Path.Combine(destination, Id + LeftFiles.ListSuffix)));
            Assert.False(_fs.Directory.Exists(left));
            Assert.False(_fs.File.Exists(left + LeftFiles.ListSuffix));
            Assert.Empty(_fs.Directory.GetDirectories(Root)); // 作りかけも片付く
        }

        [Fact]
        public void 残す_同じ本番の置き場所が2つあれば_2つ目は別のフォルダに分ける()
        {
            MakeLeft(".left_20261213093000", new[] { "a.log" }, new[] { "add\ta.log" });
            MakeLeft(".rolledback_20261213100000", new[] { "a.log" }, null); // 同じ名前のファイル
            string destination = _leftFiles.NewDestination(new DateTime(2026, 12, 13, 9, 30, 0));

            Assert.Equal(2, _leftFiles.Keep(_leftFiles.Find(new[] { RestoreTask() }), destination, _config.Msg));

            Assert.True(_fs.File.Exists(Path.Combine(destination, Id, "a.log")));
            Assert.True(_fs.File.Exists(Path.Combine(destination, Id + "_2", "a.log")));
            Assert.True(_fs.File.Exists(Path.Combine(destination, Id + "_2" + LeftFiles.ListSuffix)));
        }

        [Fact]
        public void 残す_長すぎて置けないファイルがあれば_何も移さずに止める()
        {
            string left = MakeLeft(".left_20261213093000", new[] { "short.log", new string('x', 200) + ".log" }, null);
            string destination = Path.Combine(@"D:\" + new string('k', 40), "20261213_093000");

            var ex = Assert.Throws<PathTooLongException>(() => _leftFiles.Keep(_leftFiles.Find(new[] { RestoreTask() }), destination, _config.Msg));

            Assert.Contains(destination, ex.Message);
            Assert.True(_fs.File.Exists(Path.Combine(left, "short.log"))); // 置き場所にそのまま残る（次に起動したときに、また聞く）
            Assert.False(_fs.Directory.Exists(destination));
        }

        [Fact]
        public void 残す先は_取り消した日時の新しいフォルダ_同じ秒なら連番()
        {
            var now = new DateTime(2026, 12, 13, 9, 30, 0);
            string first = _leftFiles.NewDestination(now);
            Assert.Equal(Path.Combine(_config.LeftFilesDir, "20261213_093000"), first);

            _fs.Directory.CreateDirectory(first);
            Assert.Equal(Path.Combine(_config.LeftFilesDir, "20261213_093000_2"), _leftFiles.NewDestination(now));
        }

        [Fact]
        public void 消す_読み取り専用のファイルも消え_置き場所も一覧も残らない()
        {
            string left = MakeLeft(".left_20261213093000", new[] { "order.csv", @"Logs\a.log" }, new[] { "add\torder.csv", @"add	Logs\a.log" });
            _fs.File.SetAttributes(Path.Combine(left, "order.csv"), FileAttributes.ReadOnly);

            Assert.Equal(2, _leftFiles.Delete(_leftFiles.Find(new[] { RestoreTask() })));

            Assert.False(_fs.Directory.Exists(left));
            Assert.False(_fs.File.Exists(left + LeftFiles.ListSuffix));
            Assert.Empty(_leftFiles.Find(new[] { RestoreTask() }));
        }
    }
}
