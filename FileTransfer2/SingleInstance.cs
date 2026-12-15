using System;
using System.Threading;

namespace FileTransfer2
{
    /// <summary>
    /// 同じ設定ファイルで、アプリを2つ起動させない（記録の書き手を1人にする。design.md 2-1 の K1）。
    /// </summary>
    /// <remarks>
    /// <para>【理由】2つ起動すると、どちらも「自分だけが書いている」つもりで、ログ・取り消し用の計画・自動処理の Plan フォルダを書く。
    /// ログは書けなかった行が黙って抜け、実行役の「1つずつ実行する」もアプリの中でしか効かない。</para>
    /// <para>【見分け方】設定ファイルのフルパスから名前を作った Mutex（Windows が持つ「使用中」の印）。
    /// 設定ファイルが違えば記録の置き場所も違うので、同時に起動してよい（テストは、テストごとに別の設定で並べて起動する）。</para>
    /// <para>【範囲】同じ PC の中だけ（ほかのユーザーのものも含む）。2台の PC は、バックアップは使用中の印（.lock）で、
    /// 取り消しの順番は「リリースは1台から」で扱う（design.md 4-8・4-10）。</para>
    /// <para>アプリが落ちても、Windows が印を外すので、次の起動は止まらない。</para>
    /// </remarks>
    public sealed class SingleInstance : IDisposable
    {
        private readonly Mutex _mutex;

        /// <summary>
        /// 取れた印を持つ。作るのは TryAcquire だけ。
        /// </summary>
        private SingleInstance(Mutex mutex)
        {
            _mutex = mutex;
        }

        /// <summary>
        /// 使用中の印を取る。同じ設定ファイルでほかのアプリが起動していれば null。
        /// </summary>
        public static SingleInstance TryAcquire(string settingsFullPath)
        {
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, MutexName(settingsFullPath));
            }
            catch (UnauthorizedAccessException)
            {
                // ほかのユーザーが起動していて、印を開く権限がない
                return null;
            }

            bool acquired;
            try
            {
                acquired = mutex.WaitOne(0, false);
            }
            catch (AbandonedMutexException)
            {
                // 前のアプリが印を持ったまま落ちた。印はこちらに移っている
                acquired = true;
            }
            if (!acquired)
            {
                mutex.Dispose();
                return null;
            }
            return new SingleInstance(mutex);
        }

        /// <summary>
        /// 印の名前。設定ファイルのフルパス（大文字小文字は区別しない）から作る。Global\ はほかのユーザーとも共通の名前。
        /// </summary>
        public static string MutexName(string settingsFullPath)
        {
            return @"Global\FileTransfer2_" + FileTransferEngine.SnapshotName(settingsFullPath);
        }

        /// <summary>
        /// 印を外す（アプリを閉じるとき）。
        /// </summary>
        public void Dispose()
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }
}
