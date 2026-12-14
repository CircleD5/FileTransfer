using System.IO;
using Newtonsoft.Json.Linq;
using Xunit;
using FileTransfer2;

namespace UT
{
    public class AppConfigTests
    {
        #region settings.config / forbidden_paths.txt

        [Fact]
        public void 正しい設定ファイル_値が読み込まれる()
        {
            using (var temp = new TempConfigFiles())
            {
                temp.WriteForbiddenPaths("# コメント行は無視", "", @"C:\Windows");

                var config = temp.LoadConfig();

                Assert.Equal(30000, config.AutoRunIntervalMs);
                Assert.Equal(0, config.RowDelayMs);
                Assert.Equal(Path.Combine(temp.Dir, @"AutoRun\Plan"), config.AutoRunPlanDir);
                Assert.Equal(Path.Combine(temp.Dir, @"Profiles\Release"), config.ReleaseProfilesDir);
                Assert.Equal(new[] { @"C:\Windows" }, config.ForbiddenPaths);
            }
        }

        // settings.config のチェック（抜け・値の誤り・書き間違い）は .NET 標準の仕組みに任せている。
        // ここでは、SettingsSection の宣言が効いているかを、代表的な項目で確かめる。

        [Fact]
        public void 触らない場所がリンクを通っていたら_起動時にエラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                // 本物のジャンクション（リンク先もテスト用の一時フォルダの中）
                string real = Path.Combine(temp.Dir, "Real");
                string link = Path.Combine(temp.Dir, "Link");
                Directory.CreateDirectory(Path.Combine(real, "Keep"));
                var info = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"") { CreateNoWindow = true, UseShellExecute = false };
                using (var process = System.Diagnostics.Process.Start(info)) process.WaitForExit();
                try
                {
                    string forbidden = Path.Combine(link, "Keep");
                    temp.WriteForbiddenPaths(forbidden);

                    var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                    Assert.Equal(Messages.Format(temp.Msg.Config.PathThroughLink, forbidden, link), ex.Message);
                }
                finally
                {
                    Directory.Delete(link, recursive: false); // ジャンクションだけを消す（リンク先には触らない）
                }
            }
        }

        [Fact]
        public void 設定ファイルがない場合_エラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                File.Delete(temp.SettingsPath);

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Equal(Messages.Format(temp.Msg.Config.FileNotFound, temp.SettingsPath), ex.Message);
            }
        }

        [Fact]
        public void fileTransferの設定がない場合_エラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                File.WriteAllText(temp.SettingsPath, "<configuration />");

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Equal(Messages.Format(temp.Msg.Config.SectionMissing, temp.SettingsPath, SettingsSection.Name), ex.Message);
            }
        }

        [Theory]
        [InlineData("ReleaseProfilesDir")] // 文字列の項目
        [InlineData("RowDelayMs")]     // 数値の項目
        [InlineData("DefaultProfile")] // 値は空でよい項目も、項目そのものは必須
        public void 項目がない場合_項目名入りのエラーになる(string key)
        {
            using (var temp = new TempConfigFiles())
            {
                var settings = temp.ValidSettings();
                settings.Remove(key);
                temp.WriteSettings(settings);

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains(key, ex.Message);
                Assert.Contains(temp.SettingsPath, ex.Message);
            }
        }

        [Fact]
        public void 必須の文字列が空の場合_エラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                var settings = temp.ValidSettings();
                settings["LogDir"] = "";
                temp.WriteSettings(settings);

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains("LogDir", ex.Message);
            }
        }

        [Fact]
        public void 値が空でよい項目_空なら空として読まれる()
        {
            using (var temp = new TempConfigFiles())
            {
                Assert.Equal("", temp.LoadConfig().DefaultProfile);
            }
        }

        [Fact]
        public void 知らない項目がある場合_書き間違いとしてエラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                var settings = temp.ValidSettings();
                settings["BackupDirr"] = Path.Combine(temp.Dir, "Backup");
                temp.WriteSettings(settings);

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains("BackupDirr", ex.Message);
            }
        }

        [Fact]
        public void パスの解釈_相対パスはexeのフォルダ基準で_絶対パスはそのまま()
        {
            var config = new AppConfig();

            Assert.Equal(Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, @"Logs\a.log"), config.GetFullPath(@"Logs\a.log"));
            Assert.Equal(@"D:\Data\a.log", config.GetFullPath(@"D:\Data\a.log"));
        }

        [Theory]
        [InlineData("AutoRunIntervalMs", "abc")]
        [InlineData("AutoRunIntervalMs", "0")]   // タイマーの間隔は 1 以上
        [InlineData("RowDelayMs", "-1")]
        [InlineData("LogRetentionDays", "-1")]
        public void 数値が不正な場合_エラーになる(string key, string value)
        {
            using (var temp = new TempConfigFiles())
            {
                var settings = temp.ValidSettings();
                settings[key] = value;
                temp.WriteSettings(settings);

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains(key, ex.Message);
            }
        }

        [Theory]
        [InlineData("forbidden_paths.txt")]
        [InlineData("messages.json")]
        [InlineData("deploy_keep.txt")]
        public void 参照先のファイルがない場合_エラーになる(string fileName)
        {
            using (var temp = new TempConfigFiles())
            {
                File.Delete(Path.Combine(temp.Dir, fileName));

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains(fileName, ex.Message);
            }
        }

        [Fact]
        public void 作業用フォルダ_まとめて作られる()
        {
            using (var temp = new TempConfigFiles())
            {
                var config = temp.LoadConfig();

                config.CreateFolders();

                Assert.True(Directory.Exists(config.LogDir));
                Assert.True(Directory.Exists(config.FileOperationProfilesDir));
                Assert.True(Directory.Exists(config.ReleaseProfilesDir));
                Assert.True(Directory.Exists(config.RestorePlansDir));
                Assert.True(Directory.Exists(config.AutoRunErrorDir));
            }
        }

        [Fact]
        public void 作業用フォルダ_作れない場合_フォルダ名入りのエラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                // 同じ名前のファイルがあるとフォルダは作れない
                string blocked = Path.Combine(temp.Dir, "blocked");
                File.WriteAllText(blocked, "");
                var settings = temp.ValidSettings();
                settings["LogDir"] = Path.Combine(blocked, "Logs");
                temp.WriteSettings(settings);
                var config = temp.LoadConfig();

                var ex = Assert.Throws<ConfigException>(() => config.CreateFolders());

                Assert.Contains(Path.Combine(blocked, "Logs"), ex.Message);
            }
        }

        #endregion

        #region forbidden_paths.txt / deploy_keep.txt（絶対パスの一覧）

        [Fact]
        public void パスの一覧_絶対パスが_そろえた形で読み込まれる()
        {
            using (var temp = new TempConfigFiles())
            {
                temp.WriteDeployKeep(
                    "# コメント行は無視",
                    "",
                    "\"D:\\App\\Data\"",           // 前後の " は取り除く
                    @"D:\App\Logs\",               // 末尾の \ は取り除く
                    @"D:\App\Sub\..\Runtime",      // 「..」は実際に指す場所にそろえる
                    @"\\server\share\App\Logs");   // ネットワークのパスも使える

                var paths = temp.LoadConfig().DeployKeepPaths;

                Assert.Equal(new[] { @"D:\App\Data", @"D:\App\Logs", @"D:\App\Runtime", @"\\server\share\App\Logs" }, paths);
            }
        }

        [Theory]
        [InlineData("Logs")]            // 相対パス
        [InlineData("\\Logs")]          // ドライブのない「\」から始まるパス
        [InlineData("C:Logs")]          // 「C:」の後に \ がない
        [InlineData("D:\\App\\Da|ta")]  // パスに使えない文字
        public void パスの一覧_絶対パスでない場合_ファイル名と行番号つきのエラーになる(string line)
        {
            using (var temp = new TempConfigFiles())
            {
                // 禁止パスと残すものの一覧は、同じ読み方をする
                temp.WriteForbiddenPaths("# 1行目はコメント", line);
                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());
                Assert.Equal(Messages.Format(temp.Msg.Config.PathListInvalid, temp.ForbiddenPath, 2, line), ex.Message);

                temp.WriteForbiddenPaths();
                temp.WriteDeployKeep("# 1行目はコメント", line);
                ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());
                Assert.Equal(Messages.Format(temp.Msg.Config.PathListInvalid, temp.DeployKeepPath, 2, line), ex.Message);
            }
        }

        #endregion

        #region messages.json

        [Fact]
        public void 文言ファイル_読み込まれる()
        {
            using (var temp = new TempConfigFiles())
            {
                var config = temp.LoadConfig();

                Assert.Equal("完了", config.Msg.Status.Done);
                Assert.Equal("コピー", config.Msg.Actions[TransferAction.Copy]);
            }
        }

        [Theory]
        [InlineData("Status", "Done")]          // グループの中の項目が足りない
        [InlineData("Run", null)]               // グループごと足りない
        [InlineData("Actions", "Move")]         // 処理種別の表示名が足りない
        [InlineData("Modes", "DeleteFilesOnly")] // モードの表示名が足りない
        [InlineData("DestHints", "Restore")]     // セルの説明が足りない
        [InlineData("Config", "SettingsInvalid")] // 設定エラーの文言が足りない
        public void 文言ファイル_項目が足りない場合_エラーになる(string group, string item)
        {
            using (var temp = new TempConfigFiles())
            {
                temp.EditMessages(json =>
                {
                    if (item == null) json.Remove(group);
                    else ((JObject)json[group]).Remove(item);
                });

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                // 項目を消したときは項目名が、グループごと消したときはグループ名が、エラーに書かれる
                string expected = group;
                if (item != null) expected = item;
                Assert.Contains(expected, ex.Message);
            }
        }

        [Fact]
        public void 文言ファイル_知らない項目がある場合_書き間違いとしてエラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                temp.EditMessages(json => ((JObject)json["Status"]).Add("Dnoe", "完了"));

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains("Dnoe", ex.Message);
            }
        }

        [Fact]
        public void 文言ファイル_空の場合_エラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                File.WriteAllText(temp.MessagesPath, "");

                var ex = Assert.Throws<ConfigException>(() => temp.LoadConfig());

                Assert.Contains(temp.MessagesPath, ex.Message);
            }
        }

        [Fact]
        public void 文言ファイル_JSONの書式が壊れている場合_エラーになる()
        {
            using (var temp = new TempConfigFiles())
            {
                File.WriteAllText(temp.MessagesPath, "{ \"Ui\": ");

                Assert.Throws<ConfigException>(() => temp.LoadConfig());
            }
        }

        [Theory]
        [InlineData("[{0}行目] 失敗: {1}", "[3行目] 失敗: 理由")]
        [InlineData("[{0}行目] 失敗: {5}", "[{0}行目] 失敗: {5}")] // {} の番号を間違えても落ちず、文言をそのまま返す
        public void 文言の埋め込み(string template, string expected)
        {
            Assert.Equal(expected, Messages.Format(template, 3, "理由"));
        }

        #endregion
    }
}
