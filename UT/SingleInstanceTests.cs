using System;
using System.IO;
using System.Threading;
using Xunit;
using FileTransfer2;

namespace UT
{
    /// <summary>
    /// 2つ目の起動を止める印（SingleInstance）のテスト。
    /// 印は「同じスレッドなら何度でも取れる」ので、2つ目のアプリの代わりに、別のスレッドから取ってみる。
    /// 設定ファイルのパスは名前に使うだけで、ファイルは作らない（毎回違うパスにして、動いているアプリとぶつからないようにする）。
    /// </summary>
    public class SingleInstanceTests
    {
        private static string NewSettingsPath() => Path.Combine(Path.GetTempPath(), "ft2-single-" + Guid.NewGuid().ToString("N"), "settings.config");

        /// <summary>
        /// 別のスレッド（2つ目のアプリの代わり）から印を取ってみる。取れたら、すぐ外す。
        /// Task.Run は待つ側のスレッドで実行されることがある（同じスレッドだと印が取れてしまう）ので、スレッドを自分で作る。
        /// </summary>
        private static bool CanAcquireFromAnotherThread(string settingsPath)
        {
            bool acquired = false;
            var thread = new Thread(() =>
            {
                using (SingleInstance other = SingleInstance.TryAcquire(settingsPath))
                {
                    acquired = other != null;
                }
            });
            thread.Start();
            thread.Join();
            return acquired;
        }

        [Fact]
        public void 同じ設定ファイルでは2つ目が取れず_1つ目を閉じれば取れる()
        {
            string settings = NewSettingsPath();

            using (SingleInstance first = SingleInstance.TryAcquire(settings))
            {
                Assert.NotNull(first);
                Assert.False(CanAcquireFromAnotherThread(settings));
                Assert.False(CanAcquireFromAnotherThread(settings.ToUpperInvariant())); // パスの大文字小文字は区別しない
            }

            Assert.True(CanAcquireFromAnotherThread(settings));
        }

        [Fact]
        public void 設定ファイルが違えば_同時に取れる()
        {
            using (SingleInstance first = SingleInstance.TryAcquire(NewSettingsPath()))
            {
                Assert.NotNull(first);
                Assert.True(CanAcquireFromAnotherThread(NewSettingsPath()));
            }
        }
    }
}
