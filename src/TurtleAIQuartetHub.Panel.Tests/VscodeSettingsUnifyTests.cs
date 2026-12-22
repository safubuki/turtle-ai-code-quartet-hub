using System.IO;
using System.Text.Json;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

// 「いつもの VS Code」とパネルの設定の引き継ぎ、設定の見える化、残留プロセスの判別、保存の安全性の回帰を確認する。
internal static class VscodeSettingsUnifyTests
{
    public static void Run(List<string> failures)
    {
        void Verify(string name, Func<bool> assertion)
        {
            try
            {
                if (!assertion())
                {
                    failures.Add(name);
                }
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ex.Message}");
            }
        }

        // --- JSONC の編集
        Verify("JSONC: 末尾が行コメントでもカンマを値の直後へ入れて壊さない", () =>
        {
            var text = JsoncObject.Set("{\n  \"a\": 1 // メモ\n  // \"http.proxy\": \"x\"\n}\n", "b", "2");
            return text == "{\n  \"a\": 1, // メモ\n  // \"http.proxy\": \"x\"\n  \"b\": 2\n}\n"
                && JsoncObject.ReadRawValues(text) is { Count: 2 };
        });
        Verify("JSONC: 入れ子の中とコメント内の同名キーは書き換えない", () =>
        {
            const string original = "{\n  /* \"k\": 0 */\n  \"[python]\": {\n    \"k\": 1\n  },\n  \"url\": \"http://x//y\",\n  \"k\": 2,\n}";
            return JsoncObject.Set(original, "k", "3") == original.Replace("\"k\": 2", "\"k\": 3", StringComparison.Ordinal);
        });
        Verify("JSONC: 項目の追加と削除で元の文面へ戻る", () =>
        {
            foreach (var original in new[] { "{\n  \"a\": 1\n}\n", "{\r\n  \"a\": 1,\r\n  \"b\": [1, 2]\r\n}", "{\n}\n" })
            {
                if (JsoncObject.Remove(JsoncObject.Set(original, "z", "\"v\""), "z") != original)
                {
                    return false;
                }
            }

            return JsoncObject.Remove("{\n  \"a\": 1,\n  \"b\": 2\n}", "a") == "{\n  \"b\": 2\n}";
        });
        Verify("JSONC: 空と 1 行の書き方にも追加できる", () =>
            JsoncObject.ReadRawValues(JsoncObject.Set("", "a", "true"))["a"] == "true"
            && JsoncObject.ReadRawValues(JsoncObject.Set("{ \"a\": 1 }", "b", "{\"c\":[]}")) is { Count: 2 });
        Verify("JSONC: 閉じていない内容は推測で直さず失敗させる", () =>
        {
            try
            {
                _ = JsoncObject.Set("{ \"a\": \"x ", "b", "1");
                return false;
            }
            catch (InvalidDataException)
            {
                return true;
            }
        });

        // --- 専用プロファイルへの引き継ぎ
        Verify("引き継ぎ: リンクが保存で切れたあとも、単体の VS Code の変更が次の起動でパネルへ届く", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{\n  \"editor.fontSize\": 14\n}");
            temp.Launch();
            // VS Code と同じく、別ファイルへ書いて置き換える保存（ハードリンクが切れる）。
            temp.WriteStandard("{\n  // 大きめ\n  \"editor.fontSize\": 18,\n  \"claudeCode.preferredLocation\": \"panel\"\n}");
            temp.Launch();
            var values = temp.ReadSlot();
            return values["editor.fontSize"] == "18"
                && values["claudeCode.preferredLocation"] == "\"panel\""
                && values[VscodeUserSettings.RestoreWindowsKey] == "\"none\""
                && File.ReadAllText(temp.SlotSettings).Contains("// 大きめ", StringComparison.Ordinal)
                && !File.ReadAllText(temp.StandardSettings).Contains(VscodeUserSettings.RestoreWindowsKey, StringComparison.Ordinal);
        });
        Verify("引き継ぎ: パネルで変えた項目は残し、単体側だけが変えた項目・消した項目を反映する", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{\n  \"a\": 1,\n  \"b\": 1,\n  \"c\": 1,\n  \"d\": 1\n}");
            temp.Launch();
            temp.WriteSlot("{\n  // パネルのメモ\n  \"a\": 9,\n  \"b\": 1,\n  \"c\": 1,\n  \"d\": 1\n}");
            temp.WriteStandard("{\n  \"a\": 2,\n  \"b\": 2,\n  \"d\": 1,\n  \"e\": {\"x\": true}\n}");
            temp.Launch();
            temp.Launch();
            var values = temp.ReadSlot();
            return values["a"] == "9" && values["b"] == "2" && !values.ContainsKey("c") && values["d"] == "1"
                && JsoncObject.ValuesEqual(values["e"], "{ \"x\": true }")
                && File.ReadAllText(temp.SlotSettings).Contains("// パネルのメモ", StringComparison.Ordinal);
        });
        Verify("引き継ぎ: 基準が無い既存環境では勝手に書き換えず、違いとして示す", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{ \"a\": 2, \"b\": 1 }");
            temp.WriteSlot("{ \"a\": 1 }");
            temp.Launch();
            var untouched = temp.ReadSlot()["a"] == "1" && !temp.ReadSlot().ContainsKey("b");
            var differences = VscodeSettingsSync.GetDifferences(temp.Slot, temp.Standard);
            // 以後の変更は、この時点を基準に届く。
            temp.WriteStandard("{ \"a\": 2, \"b\": 1, \"c\": 3 }");
            temp.Launch();
            return untouched && differences.SequenceEqual(["a", "b"]) && temp.ReadSlot()["c"] == "3" && temp.ReadSlot()["a"] == "1";
        });
        Verify("引き継ぎ: 壊れた settings.json のときはパネル側を変えず、直ったあとに届く", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{ \"a\": 1 }");
            temp.Launch();
            temp.WriteSlot("{ \"a\": 1, \"p\": 1 }");
            temp.WriteStandard("{ \"a\": ");
            try
            {
                temp.Launch();
            }
            catch (InvalidDataException)
            {
            }

            var kept = temp.ReadSlot()["a"] == "1";
            temp.WriteStandard("{ \"a\": 5 }");
            temp.Launch();
            return kept && temp.ReadSlot()["a"] == "5" && temp.ReadSlot()["p"] == "1";
        });
        Verify("引き継ぎ: キーボードショートカットとスニペットも届き、パネルで変えたものは残す", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{}");
            temp.WriteStandardFile("keybindings.json", "[1]");
            temp.WriteStandardFile("snippets/cs.json", "{}");
            temp.WriteStandardFile("mcp.json", "{\"v\":1}");
            temp.Launch();
            File.WriteAllText(Path.Combine(temp.Slot, "User", "mcp.json"), "{\"v\":\"panel\"}");
            File.Delete(Path.Combine(temp.Slot, "User", "snippets", "cs.json"));
            temp.WriteStandardFile("keybindings.json", "[2]");
            temp.WriteStandardFile("mcp.json", "{\"v\":2}");
            temp.Launch();
            return File.ReadAllText(Path.Combine(temp.Slot, "User", "keybindings.json")) == "[2]"
                && File.ReadAllText(Path.Combine(temp.Slot, "User", "mcp.json")) == "{\"v\":\"panel\"}"
                && !File.Exists(Path.Combine(temp.Slot, "User", "snippets", "cs.json"));
        });
        Verify("揃える: 控えを残して同じ内容にし、いつもの側は変えない", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{ \"a\": 2 }");
            temp.WriteSlot("{ \"a\": 1, \"p\": 1 }");
            var before = File.ReadAllText(temp.StandardSettings);
            var changed = VscodeSettingsSync.AlignToStandard(temp.Slot, temp.Standard, new AppConfig());
            return changed == 1
                && VscodeSettingsSync.GetDifferences(temp.Slot, temp.Standard).Count == 0
                && File.ReadAllText(temp.SlotSettings + ".quartet-bak") == "{ \"a\": 1, \"p\": 1 }"
                && File.ReadAllText(temp.StandardSettings) == before
                && VscodeSettingsSync.AlignToStandard(temp.Slot, temp.Standard, new AppConfig()) == 0;
        });

        // --- 切り替え後のデータ保持
        Verify("切り替え: 共有へ切り替えた直後の自動回収では、サインインや履歴を消さずキャッシュだけ回収する", () =>
        {
            using var temp = new TempProfiles();
            var slot = Directory.CreateDirectory(Path.Combine(temp.Root, "state", "user-data", "A")).FullName;
            Directory.CreateDirectory(Path.Combine(slot, "User", "globalStorage"));
            Directory.CreateDirectory(Path.Combine(slot, "Cache"));
            File.WriteAllText(Path.Combine(slot, "User", "globalStorage", "state.vscdb"), "keep");
            File.WriteAllText(Path.Combine(slot, "Cache", "c"), "cache");
            var config = new AppConfig { CodeCommand = "notepad", StateDirectory = Path.Combine(temp.Root, "state"), KeepDedicatedUserData = true };
            SlotUserDataPaths.ReclaimUnusedUserData(config, null, () => false);
            var kept = File.Exists(Path.Combine(slot, "User", "globalStorage", "state.vscdb")) && !Directory.Exists(Path.Combine(slot, "Cache"));
            config.KeepDedicatedUserData = false;
            SlotUserDataPaths.ReclaimUnusedUserData(config, null, () => false);
            return kept && !Directory.Exists(slot);
        });

        // --- 見える化
        Verify("見える化: フォルダの上書き・接続先・プロファイルを示す", () =>
        {
            using var temp = new TempProfiles();
            temp.WriteStandard("{}");
            var folder = Directory.CreateDirectory(Path.Combine(temp.Root, "my repo", ".vscode")).Parent!.FullName;
            File.WriteAllText(Path.Combine(folder, ".vscode", "settings.json"), "{ // c\n \"x\": 1, \"y\": 2, }");
            var uri = "file:///" + folder.Replace('\\', '/').Replace(":", "%3A").Replace(" ", "%20");
            temp.WriteStandardFile("globalStorage/storage.json", JsonSerializer.Serialize(new
            {
                userDataProfiles = new[] { new { location = "abc", name = "仕事用" } },
                profileAssociations = new { workspaces = new Dictionary<string, string> { [uri] = "abc" } }
            }));
            var rows = VscodeSettingsInspector.Inspect(
                [
                    new("A", "A", folder),
                    new("B", "B", "vscode-remote://ssh-remote%2Bdev-host/home/me/app"),
                    new("C", "C", "")
                ],
                new AppConfig(),
                temp.Standard);
            return rows[0].Summary == "いつもの設定 ＋ VS Code プロファイル「仕事用」 ＋ このフォルダの設定 2 項目が優先"
                && rows[0].FolderName == "my repo" && rows[0].HasWorkspaceSettings
                && rows[1].Summary == "いつもの設定 ＋ 接続先（dev-host）の設定" && rows[1].FolderName == "app"
                && rows[2].Summary == "いつもの設定" && !rows[2].HasWorkspaceSettings;
        });

        // --- 環境変数
        Verify("環境変数: Windows の現在値へ合わせ、親の VS Code 専用の変数だけを外す", () =>
        {
            var changes = ProcessEnvironmentRefresher.ComputeChanges(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["PATH"] = "old", ["VSCODE_IPC_HOOK"] = "x", ["ELECTRON_RUN_AS_NODE"] = "1", ["MY_SESSION"] = "keep", ["REMOVED"] = "1", ["SAME"] = "s"
                },
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Path"] = "new", ["SAME"] = "s", ["ADDED"] = "a" },
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["REMOVED"] = "1" });
            return changes.Count == 5 && changes["PATH"] == "new" && changes["ADDED"] == "a"
                && changes["VSCODE_IPC_HOOK"] is null && changes["ELECTRON_RUN_AS_NODE"] is null && changes["REMOVED"] is null;
        });
        Verify("環境変数: 実機の現在値を読める", () =>
            ProcessEnvironmentRefresher.ReadUserEnvironment() is { } latest
            && latest.ContainsKey("SystemRoot") && latest.ContainsKey("USERPROFILE") && latest.ContainsKey("PATH") && latest.ContainsKey("APPDATA"));

        // --- 残留プロセス
        Verify("残留プロセス: 窓の無い一族だけを対象にし、使用中・起動直後・コマンド待ちは外す", () =>
        {
            var now = DateTime.UtcNow;
            VscodeProcessInfo Code(int id, int minutes) => new(id, "Code", @"C:\Code.exe", now.AddMinutes(-minutes), 1, "S", "");
            var processes = new Dictionary<int, VscodeLingeringProcesses.ProcessNode>
            {
                [1] = new(0, "explorer"),
                [10] = new(1, "Code"), [11] = new(10, "Code"), [12] = new(11, "cmd"), [13] = new(12, "Code"), // 窓あり（孫は cmd 経由）
                [20] = new(999, "Code"), [21] = new(20, "Code"),                                               // 残留
                [30] = new(998, "Code"),                                                                       // 起動直後
                [40] = new(1, "pwsh"), [41] = new(40, "Code"),                                                 // code --wait
                [50] = new(10, "Code")                                                                         // 親番号の使い回し（10 より古い）
            };
            var lingering = VscodeLingeringProcesses.Classify(
                [Code(10, 60), Code(11, 60), Code(13, 50), Code(20, 90), Code(21, 80), Code(30, 0), Code(41, 30), Code(50, 600)],
                processes,
                new HashSet<int> { 10 },
                now);
            return lingering.SetEquals([20, 21, 50]);
        });
        Verify("残留プロセス: 実機のプロセス一覧から自分自身と親を読める", () =>
            VscodeLingeringProcesses.SnapshotProcesses().TryGetValue(Environment.ProcessId, out var self)
            && self.ParentProcessId > 0 && self.Name.Length > 0);

        // --- 走査の効率
        Verify("走査: 新しいフォルダが増えたときは増えた分の workspace.json だけを読む", () =>
        {
            using var temp = new TempProfiles();
            var config = new AppConfig { CodeCommand = "notepad", UseDedicatedUserDataDirs = true, StateDirectory = temp.Root };
            var storage = Directory.CreateDirectory(Path.Combine(SlotUserDataPaths.GetUserDataDirectory("A", config), "User", "workspaceStorage")).FullName;
            void Add(string name)
            {
                var directory = Directory.CreateDirectory(Path.Combine(storage, name)).FullName;
                File.WriteAllText(Path.Combine(directory, "workspace.json"), $"{{\"folder\":\"file:///c%3A/work/{name}\"}}");
            }

            for (var index = 0; index < 40; index++)
            {
                Add($"repo{index}");
            }

            var start = VscodeWorkspaceState.WorkspaceJsonReadCount;
            Parallel.For(0, 4, _ => VscodeWorkspaceState.TryReadCurrentWorkspacePath("A", "repo7 - Visual Studio Code", config));
            var first = VscodeWorkspaceState.WorkspaceJsonReadCount - start;
            Add("added");
            Directory.SetLastWriteTimeUtc(storage, DateTime.UtcNow.AddSeconds(5));
            var found = VscodeWorkspaceState.TryReadCurrentWorkspacePath("A", "added - Visual Studio Code", config);
            var second = VscodeWorkspaceState.WorkspaceJsonReadCount - start - first;
            return first == 40 && second == 1 && found?.EndsWith("added", StringComparison.Ordinal) == true;
        });

        // --- 保存と読み込みの安全性
        Verify("保存: 置き換えで書き、一時ファイルを残さない", () =>
        {
            using var temp = new TempProfiles();
            var path = Path.Combine(temp.Root, "sub", "slots.json");
            AtomicFile.WriteAllText(path, "1");
            AtomicFile.WriteAllText(path, "2");
            return File.ReadAllText(path) == "2" && Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1;
        });
        Verify("読み込み: 壊れた設定ファイルでも既定値で起動し、元の内容を残して知らせる", () =>
        {
            using var temp = new TempProfiles();
            var path = Path.Combine(temp.Root, "config.json");
            File.WriteAllText(path, "{ \"gap\": 3, oops");
            var config = AppConfig.Load([path]);
            var broken = Directory.GetFiles(temp.Root, "config.json.broken-*");
            return config.LoadWarning is not null && config.Slots.Count == 4
                && broken.Length == 1 && File.ReadAllText(broken[0]) == "{ \"gap\": 3, oops";
        });
    }

    private sealed class TempProfiles : IDisposable
    {
        public TempProfiles()
        {
            Root = Path.Combine(Path.GetTempPath(), $"TurtleHub_Unify_{Guid.NewGuid():N}");
            Standard = Path.Combine(Root, "standard");
            Slot = Path.Combine(Root, "slot");
            Directory.CreateDirectory(Path.Combine(Standard, "User"));
            Directory.CreateDirectory(Path.Combine(Slot, "User"));
        }

        public string Root { get; }
        public string Standard { get; }
        public string Slot { get; }
        public string StandardSettings => VscodeUserSettings.GetSettingsFilePath(Standard);
        public string SlotSettings => VscodeUserSettings.GetSettingsFilePath(Slot);

        public void WriteStandard(string text) => AtomicFile.WriteAllText(StandardSettings, text);

        public void WriteSlot(string text) => AtomicFile.WriteAllText(SlotSettings, text);

        public void WriteStandardFile(string relativePath, string text) =>
            AtomicFile.WriteAllText(Path.Combine(Standard, "User", relativePath), text);

        public IReadOnlyDictionary<string, string> ReadSlot() => JsoncObject.ReadRawValues(File.ReadAllText(SlotSettings));

        // パネルを開く直前の準備と同じ処理。
        public void Launch() => SlotUserDataPaths.PrepareDedicatedSettings(Slot, Standard, new AppConfig(), "test");

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
