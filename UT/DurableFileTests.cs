using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Text;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// ディスクまで書き切って書く・移す（DurableFile）のテスト。書き切ったこと自体は偽物のファイルシステムでは確かめられないので、
    /// 書いた結果・移した結果と、途中のもの（.tmp）や印（読み取り専用）が残らないことを確かめる。
    /// </summary>
    public class DurableFileTests
    {
        private readonly MockFileSystem _fs = new MockFileSystem();

        [Fact]
        public void 書く_新しいファイルも上書きも_tmpは残らない()
        {
            _fs.AddDirectory(@"C:\a");
            DurableFile.WriteAllText(_fs, @"C:\a\x.path", "一回目", new UTF8Encoding(false));
            DurableFile.WriteAllLines(_fs, @"C:\a\x.path", new[] { "1行目", "2行目" }, new UTF8Encoding(false));

            Assert.Equal(new[] { "1行目", "2行目" }, _fs.File.ReadAllLines(@"C:\a\x.path"));
            Assert.False(_fs.File.Exists(@"C:\a\x.path" + DurableFile.TempSuffix));
        }

        [Fact]
        public void 書く_前に落ちて残ったtmpがあっても_上書きして書ける()
        {
            _fs.AddFile(@"C:\a\x.done" + DurableFile.TempSuffix, new MockFileData("書きかけ"));

            DurableFile.WriteAllText(_fs, @"C:\a\x.done", "記録", new UTF8Encoding(false));

            Assert.Equal("記録", _fs.File.ReadAllText(@"C:\a\x.done"));
            Assert.False(_fs.File.Exists(@"C:\a\x.done" + DurableFile.TempSuffix));
        }

        [Fact]
        public void 書き切る_中身も読み取り専用の印も変えない()
        {
            _fs.AddFile(@"C:\a\ro.txt", new MockFileData("中身") { Attributes = FileAttributes.ReadOnly });

            DurableFile.Flush(_fs, @"C:\a\ro.txt");

            Assert.Equal("中身", _fs.File.ReadAllText(@"C:\a\ro.txt"));
            Assert.True(_fs.File.GetAttributes(@"C:\a\ro.txt").HasFlag(FileAttributes.ReadOnly));
        }

        [Theory]
        [InlineData(@"C:\from\a.txt", @"C:\to\a.txt")]   // 同じドライブ：名前の変更
        [InlineData(@"C:\from\a.txt", @"D:\to\a.txt")]   // 別のドライブ：コピー → 書き切る → 元を消す
        public void 移す_元はなくなり_移した先に同じ中身がある(string from, string to)
        {
            _fs.AddFile(from, new MockFileData("中身"));
            _fs.AddDirectory(Path.GetDirectoryName(to));

            DurableFile.Move(_fs, from, to);

            Assert.False(_fs.File.Exists(from));
            Assert.Equal("中身", _fs.File.ReadAllText(to));
        }

        [Fact]
        public void 移す_別のドライブで読み取り専用でも_元を消して_移した先は読み取り専用のまま()
        {
            _fs.AddFile(@"C:\from\ro.txt", new MockFileData("中身") { Attributes = FileAttributes.ReadOnly });
            _fs.AddDirectory(@"D:\to");

            DurableFile.Move(_fs, @"C:\from\ro.txt", @"D:\to\ro.txt");

            Assert.False(_fs.File.Exists(@"C:\from\ro.txt"));
            Assert.True(_fs.File.GetAttributes(@"D:\to\ro.txt").HasFlag(FileAttributes.ReadOnly));
        }
    }
}
