using System.IO;
using System.Text.Json;
using System.Windows;
using TurtleAIQuartetHub.Panel.Models;
using TurtleAIQuartetHub.Panel.Services;

internal static class StoredSectionReturnTests
{
    public const int Count = 24;

    public static void Run(List<string> failures)
    {
        Verify("5列10行（計50件）で構成され、旧40件の slots.json（戻り先フィールドなし）を欠落なく読み込める", (store, stateDirectory) =>
        {
            var legacyDoc = new
            {
                VisibleSlots = new[]
                {
                    new { Name = "A", PanelTitle = "LegacyA", AssignedPath = @"C:\legacy\A", SavedWorkspacePath = @"C:\legacy\A", SavedWorkspaceConfirmed = true }
                },
                StoredPanels = Enumerable.Range(1, 34).Select(i => new
                {
                    Index = i,
                    PanelTitle = $"Proj{i}",
                    WorkspacePath = $@"C:\legacy\proj-{i}",
                    ApplicationId = "vscode"
                }).ToList(),
                StoredPanelPages = new[]
                {
                    new { Index = 4, CustomHeader = "仕事", HasDivider = true }
                }
            };

            File.WriteAllText(Path.Combine(stateDirectory, "slots.json"), JsonSerializer.Serialize(legacyDoc));
            var reloaded = new StatusStore(new AppConfig { StateDirectory = stateDirectory });

            return reloaded.StoredPanels.Count == 50
                && reloaded.StoredPanelPages.Count == 10
                && reloaded.StoredPanelPages.All(page => page.Slots.Count == 5)
                && reloaded.StoredPanelPages[0].RowRangeText == "1〜5"
                && reloaded.StoredPanelPages[9].RowRangeText == "46〜50"
                && reloaded.StoredPanels[0].PanelTitle == "Proj1"
                && reloaded.StoredPanels[33].PanelTitle == "Proj34"
                && !reloaded.StoredPanels[34].HasContent
                && !reloaded.StoredPanels[49].HasContent
                && reloaded.StoredPanelPages[3].HasDivider
                && reloaded.StoredPanelPages[3].CustomHeader == "仕事"
                && !reloaded.Slots[0].HasStoredReturnTarget;
        }, failures);

        Verify("区切り領域から表に出した控えを「控えへ移動」すると先頭の空きではなく元の場所へ戻る", (store, stateDir) =>
        {
            // 行 1〜3: 未分類（空きあり）、行 4〜6: 「仕事」（16〜30）
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            var workSlot = store.StoredPanels[17]; // 18 番（行 4）
            workSlot.LoadFrom("WorkProj", @"C:\work\proj", "vscode");

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();

            var shown = store.TryShowStoredPanel(workSlot, slotA, out var swapped, out var returned);
            var storedBack = store.TryStoreSlotInBack(slotA, out var restoredSlot);

            return shown && !swapped && returned is null
                && storedBack && ReferenceEquals(restoredSlot, workSlot)
                && workSlot.PanelTitle == "WorkProj"
                && !store.StoredPanels[0].HasContent
                && !slotA.HasStoredReturnTarget;
        }, failures);

        Verify("元の場所が埋まっていても同じ行→同じ区切り領域内の空きへ戻る", (store, stateDir) =>
        {
            // 行 4〜5（16〜25）が「仕事」、行 6〜10（26〜50）が「趣味」
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            store.RenameStoredPanelPage(store.StoredPanelPages[5], "趣味");

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();

            // 18 番（行 4）を取り出す
            store.StoredPanels[17].LoadFrom("WorkTarget", @"C:\work\target", "vscode");
            store.TryShowStoredPanel(store.StoredPanels[17], slotA, out _);

            // 行 4（16〜20）をすべて別のカードで埋め、行 5 の 21 番も埋めて 22 番を空ける
            for (var i = 15; i <= 20; i++)
            {
                store.StoredPanels[i].LoadFrom($"Other{i + 1}", $@"C:\work\other-{i + 1}", "vscode");
            }

            var storedBack = store.TryStoreSlotInBack(slotA, out var returnedSlot);
            return storedBack
                && returnedSlot is not null
                && returnedSlot.Index == 22
                && returnedSlot.PanelTitle == "WorkTarget"
                && !store.StoredPanels[0].HasContent;
        }, failures);

        Verify("別領域の控えと入れ替えたとき、押し出された表スロットは相手の場所ではなく自分の元の領域へ戻る", (store, stateDir) =>
        {
            // 行 1〜3: 未分類、行 4〜5: 「仕事」（16〜25）、行 6〜10: 「趣味」（26〜50）
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            store.RenameStoredPanelPage(store.StoredPanelPages[5], "趣味");

            var workHome = store.StoredPanels[16]; // 17 番（仕事）
            var hobbyHome = store.StoredPanels[27]; // 28 番（趣味）
            workHome.LoadFrom("WorkApp", @"C:\work\app", "vscode");
            hobbyHome.LoadFrom("HobbyGame", @"C:\hobby\game", "antigravity");

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();

            // 1. 仕事の 17 番をスロット A へ表示
            store.TryShowStoredPanel(workHome, slotA, out _);
            // 2. 趣味の 28 番をスロット A へ表示（入れ替え）
            var shownHobby = store.TryShowStoredPanel(hobbyHome, slotA, out var swapped1, out var returned1);

            // 押し出された WorkApp は 17 番（仕事）に戻り、28 番（趣味）は空きになるはず
            var afterFirstSwap = shownHobby && swapped1
                && ReferenceEquals(returned1, workHome)
                && workHome.PanelTitle == "WorkApp"
                && !hobbyHome.HasContent
                && slotA.PanelTitle == "HobbyGame"
                && slotA.ReturnStoredIndex == 28
                && slotA.ReturnSectionHeader == "趣味";

            // 3. もう一度 17 番（WorkApp）をスロット A へ戻すと、HobbyGame が 28 番（趣味）へ帰るはず
            var shownWorkAgain = store.TryShowStoredPanel(workHome, slotA, out var swapped2, out var returned2);
            var afterRoundTrip = shownWorkAgain && swapped2
                && ReferenceEquals(returned2, hobbyHome)
                && hobbyHome.PanelTitle == "HobbyGame"
                && !workHome.HasContent
                && slotA.PanelTitle == "WorkApp"
                && slotA.ReturnStoredIndex == 17
                && slotA.ReturnSectionHeader == "仕事";

            return afterFirstSwap && afterRoundTrip;
        }, failures);

        Verify("元の区切り領域が満杯のとき、単独控え移動も入れ替えも全体先頭の空きへ入り、取り出した席は予約席として残る", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事"); // 行 4〜5（16〜25）
            store.RenameStoredPanelPage(store.StoredPanelPages[5], "趣味"); // 行 6〜10（26〜50）

            var slotA = store.Slots[0];
            var slotB = store.Slots[1];
            slotA.ClearAssignedPanel();
            slotB.ClearAssignedPanel();

            store.StoredPanels[15].LoadFrom("Work1", @"C:\work\1", "vscode");
            store.StoredPanels[16].LoadFrom("Work2", @"C:\work\2", "vscode");
            store.TryShowStoredPanel(store.StoredPanels[15], slotA, out _);
            store.TryShowStoredPanel(store.StoredPanels[16], slotB, out _);

            // 仕事領域（16〜25）をすべて満杯にする
            for (var i = 15; i <= 24; i++)
            {
                store.StoredPanels[i].LoadFrom($"Fill{i + 1}", $@"C:\work\fill-{i + 1}", "vscode");
            }

            // 入れ替え（Work1 vs 趣味の 26 番）→ 仕事領域が満杯なので全体先頭の 1 番へ。26 番は Hobby1 の予約席として空けておく
            var hobbySlot = store.StoredPanels[25];
            hobbySlot.LoadFrom("Hobby1", @"C:\hobby\1", "vscode");
            var swappedOk = store.TryShowStoredPanel(hobbySlot, slotA, out var swapped, out var returnedSwap);

            // 単独控え移動（Work2）→ 仕事領域が満杯なので全体先頭の空き（1 番は埋まったので 2 番）へフォールバック
            var storedBackOk = store.TryStoreSlotInBack(slotB, out var returnedBack);

            return swappedOk && swapped
                && returnedSwap is not null && returnedSwap.Index == 1 && returnedSwap.PanelTitle == "Work1"
                && !hobbySlot.HasContent
                && hobbySlot.IsReserved && hobbySlot.ReservedBySlotName == "A"
                && slotA.ReturnStoredIndex == 26
                && storedBackOk && returnedBack is not null && returnedBack.Index == 2 && returnedBack.PanelTitle == "Work2";
        }, failures);

        Verify("戻り先記憶が slots.json に永続化され、アプリ再起動後も元の領域・場所へ戻れる", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[6], "ツール"); // 行 7〜10（31〜50）
            var toolSlot = store.StoredPanels[32]; // 33 番
            toolSlot.LoadFrom("MyTool", @"C:\tools\mytool", "vscode");

            var slotC = store.Slots[2];
            slotC.ClearAssignedPanel();
            store.TryShowStoredPanel(toolSlot, slotC, out _);

            // 再起動をシミュレートして新しい StatusStore を読み込む
            var restarted = new StatusStore(store.Config);
            var restoredSlotC = restarted.Slots[2];
            var hadMemory = restoredSlotC.ReturnStoredIndex == 33
                && restoredSlotC.ReturnSectionHeader == "ツール"
                && restoredSlotC.ReturnSectionStartPageIndex == 7;

            var storedBack = restarted.TryStoreSlotInBack(restoredSlotC, out var returnedSlot);
            return hadMemory && storedBack && returnedSlot is not null && returnedSlot.Index == 33 && returnedSlot.PanelTitle == "MyTool";
        }, failures);

        Verify("表スロット同士の入替・挿入移動でも戻り先記憶がプロジェクトに付いて移動する", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            store.StoredPanels[18].LoadFrom("WorkMove", @"C:\work\move", "vscode");

            var slotA = store.Slots[0];
            var slotD = store.Slots[3];
            slotA.ClearAssignedPanel();
            slotD.ClearAssignedPanel();

            store.TryShowStoredPanel(store.StoredPanels[18], slotA, out _);
            store.SwapSlotContents(slotA, slotD);

            var afterSwap = !slotA.HasStoredReturnTarget
                && slotD.ReturnStoredIndex == 19
                && slotD.ReturnSectionHeader == "仕事";

            var storedBack = store.TryStoreSlotInBack(slotD, out var returnedSlot);
            return afterSwap && storedBack && returnedSlot is not null && returnedSlot.Index == 19 && returnedSlot.PanelTitle == "WorkMove";
        }, failures);

        Verify("区切り線の名前を変更したあとでも表スロットの記憶名が追従し、目的の領域へ戻れる", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事"); // 行 4〜10
            store.StoredPanels[15].LoadFrom("RenamedSecProj", @"C:\work\renamed", "vscode");

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[15], slotA, out _);

            // 区切り線名を「仕事」→「業務」へ変更
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "業務");
            var headerFollowed = slotA.ReturnSectionHeader == "業務";

            var storedBack = store.TryStoreSlotInBack(slotA, out var returnedSlot);
            return headerFollowed && storedBack && returnedSlot is not null && returnedSlot.Index == 16;
        }, failures);

        Verify("区切り線を別の行へ移し替えた場合でも、区切り名で新しい領域を探して戻れる", (store, stateDir) =>
        {
            // 最初: 行 4〜5 が「仕事」（16〜25）
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            store.RenameStoredPanelPage(store.StoredPanelPages[5], "その他");
            store.StoredPanels[15].LoadFrom("MovedSecProj", @"C:\work\movedsec", "vscode");

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[15], slotA, out _);

            // 行 4 の「仕事」を消し、行 8（36〜50）に「仕事」を引き直す
            store.SetStoredPanelPageDivider(store.StoredPanelPages[3], false);
            store.RenameStoredPanelPage(store.StoredPanelPages[7], "仕事");

            var storedBack = store.TryStoreSlotInBack(slotA, out var returnedSlot);
            return storedBack && returnedSlot is not null && returnedSlot.Index == 36 && returnedSlot.PanelTitle == "MovedSecProj";
        }, failures);

        Verify("名前なしの区切り線領域から出した控えも、同じ領域内の空きへ戻る", (store, stateDir) =>
        {
            // 行 5（21〜30）と行 7（31〜50）に名前なし区切り線
            store.SetStoredPanelPageDivider(store.StoredPanelPages[4], true);
            store.SetStoredPanelPageDivider(store.StoredPanelPages[6], true);

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();
            store.StoredPanels[20].LoadFrom("UnnamedSecProj", @"C:\work\unnamed", "vscode");
            store.TryShowStoredPanel(store.StoredPanels[20], slotA, out _);

            // 元の 21 番を別カードで埋める
            store.StoredPanels[20].LoadFrom("Blocker", @"C:\work\blocker", "vscode");

            var storedBack = store.TryStoreSlotInBack(slotA, out var returnedSlot);
            return storedBack && returnedSlot is not null && returnedSlot.Index == 22 && returnedSlot.PanelTitle == "UnnamedSecProj";
        }, failures);

        Verify("区切り線へのドロップで先頭行が満杯でも、同じ領域の後続行に空きがあればそこへ移動する", (store, stateDir) =>
        {
            // 行 4〜5（16〜25）が「仕事」、行 6（26〜50）が「趣味」
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            store.RenameStoredPanelPage(store.StoredPanelPages[5], "趣味");

            // 行 4（16〜20）を満杯にする
            for (var i = 15; i <= 19; i++)
            {
                store.StoredPanels[i].LoadFrom($"WorkRow4_{i + 1}", $@"C:\work\r4-{i + 1}", "vscode");
            }

            var source = store.StoredPanels[0];
            source.LoadFrom("IncomingWork", @"C:\work\incoming", "vscode");

            var moved = store.TryMoveStoredPanelToPage(source, store.StoredPanelPages[3], out var targetSlot, out var swapped);
            return moved && !swapped
                && targetSlot is not null
                && targetSlot.Index == 21
                && targetSlot.PanelTitle == "IncomingWork"
                && !source.HasContent;
        }, failures);

        Verify("戻り先のツールチップと表示ラベルが区切り名・番号を正しく反映し、クリアで元に戻る", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事");
            var workSlot = store.StoredPanels[17]; // 18 番
            workSlot.LoadFrom("TipProj", @"C:\work\tip", "vscode");

            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();
            var defaultTip = slotA.StoreSlotToolTip;

            store.TryShowStoredPanel(workSlot, slotA, out _);
            var labeledTip = slotA.StoreSlotToolTip;
            var destinationLabel = store.FormatStoredDestinationLabel(workSlot);

            store.ClearSlotPanelInfo(slotA);
            var clearedTip = slotA.StoreSlotToolTip;

            return defaultTip == "ウィンドウを閉じて、このパネルの内容を控えに移します。"
                && labeledTip.Contains("「仕事」", StringComparison.Ordinal)
                && labeledTip.Contains("18 番", StringComparison.Ordinal)
                && destinationLabel == "「仕事」の 18 番"
                && clearedTip == defaultTip;
        }, failures);

        VerifyStatic("DragLeave 境界判定が要素の縁（0・Width・Height・1 DIP 未満）を外部扱いし中央のみ内部扱いすること", () =>
        {
            var size = new Size(104, 50);
            return TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(52, 25), size)
                && TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(2, 2), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(0, 25), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(104, 25), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(52, 0), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(52, 50), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(0.5, 25), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(103.5, 25), size)
                && !TurtleAIQuartetHub.Panel.MainWindow.IsPointStrictlyInside(new Point(-1, 25), size);
        }, failures);

        VerifyStatic("控えタイルのドロップ枠が IsDropTarget（DataTrigger）で単一管理され、ローカル値直書き・隙間通過・ドラッグ終了時の残留経路が無いこと", () =>
        {
            var slot = new StoredPanelSlot(32);
            var changedNames = new List<string?>();
            slot.PropertyChanged += (_, e) => changedNames.Add(e.PropertyName);
            slot.IsDropTarget = true;
            slot.IsDropTarget = false;

            var repoRoot = FindRepoRoot();
            var mainCs = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml.cs"));
            var mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml"));
            var endIdx = mainCs.IndexOf("private void EndCardDragDrop()", StringComparison.Ordinal);
            var endBody = endIdx >= 0 ? mainCs.Substring(endIdx, Math.Min(300, mainCs.Length - endIdx)) : string.Empty;
            var closeIdx = mainCs.IndexOf("private void CloseStoredOverview(bool animate)", StringComparison.Ordinal);
            var closeBody = closeIdx >= 0 ? mainCs.Substring(closeIdx, Math.Min(300, mainCs.Length - closeIdx)) : string.Empty;
            var setDropIdx = mainCs.IndexOf("private void SetDropTargetOverviewStoredPanel(", StringComparison.Ordinal);
            var setDropBody = setDropIdx >= 0 ? mainCs.Substring(setDropIdx, Math.Min(650, mainCs.Length - setDropIdx)) : string.Empty;

            return changedNames.Count(name => name == nameof(StoredPanelSlot.IsDropTarget)) == 2
                && !slot.IsDropTarget
                && mainXaml.Contains("Binding=\"{Binding IsDropTarget}\" Value=\"True\"", StringComparison.Ordinal)
                && mainXaml.Contains("DragOver=\"StoredOverviewRoot_DragOver\"", StringComparison.Ordinal)
                && mainCs.Contains("_dropTargetOverviewStoredPanel", StringComparison.Ordinal)
                && endBody.Contains("ClearAllCardDragDropHighlights();", StringComparison.Ordinal)
                && closeBody.Contains("ClearAllCardDragDropHighlights();", StringComparison.Ordinal)
                && setDropBody.Contains("ClearAllCardDragDropHighlights();", StringComparison.Ordinal)
                && !mainCs.Contains("SetStoredOverviewTileDropHighlight", StringComparison.Ordinal)
                && !mainCs.Contains("new Rect(element.RenderSize).Contains(", StringComparison.Ordinal);
        }, failures);

        Verify("表に出した控えの元の位置が予約状態になり、再起動・スロット入替・控え復帰に連動する", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[0], "メイン開発アプリ");
            var home = store.StoredPanels[0]; // 1 番
            home.LoadFrom("CodeHub", @"C:\work\codehub", "vscode");

            var slotD = store.Slots[3];
            slotD.ClearAssignedPanel();
            store.TryShowStoredPanel(home, slotD, out _);

            var reservedOnD = home.IsReserved
                && home.ReservedBySlotName == "D"
                && home.ReservedProjectTitle == "CodeHub"
                && home.ReservedBadgeText == "D で表示中"
                && home.OverviewDisplayTitle == "CodeHub";

            // 再起動後も予約状態が復元される
            var restarted = new StatusStore(store.Config);
            var restoredReserved = restarted.StoredPanels[0].IsReserved
                && restarted.StoredPanels[0].ReservedBySlotName == "D"
                && restarted.StoredPanels[0].ReservedProjectTitle == "CodeHub";

            // スロット D と A を入れ替えると予約主が A へ追従する
            restarted.SwapSlotContents(restarted.Slots[3], restarted.Slots[0]);
            var followedSwap = restarted.StoredPanels[0].IsReserved
                && restarted.StoredPanels[0].ReservedBySlotName == "A";

            // スロット A を控えへ戻すと 1 番に戻って予約が解除される
            var storedBack = restarted.TryStoreSlotInBack(restarted.Slots[0], out var returnedSlot);
            var clearedAfterReturn = storedBack
                && returnedSlot is not null
                && returnedSlot.Index == 1
                && !restarted.StoredPanels[0].IsReserved
                && restarted.StoredPanels[0].PanelTitle == "CodeHub";

            return reservedOnD && restoredReserved && followedSwap && clearedAfterReturn;
        }, failures);

        Verify("未記憶スロットを控え移動するとき、先頭の予約席を避けて純粋な空きへ入る", (store, stateDir) =>
        {
            // 1 番をスロット D が予約中、2 番は埋まり、3 番が純粋な空き
            store.StoredPanels[0].LoadFrom("ReservedProj", @"C:\work\reserved", "vscode");
            store.StoredPanels[1].LoadFrom("FixedProj", @"C:\work\fixed", "vscode");

            var slotD = store.Slots[3];
            slotD.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[0], slotD, out _);

            var slotB = store.Slots[1];
            slotB.ClearAssignedPanel();
            slotB.PanelTitle = "NewProj";
            slotB.Path = slotB.SavedWorkspacePath = @"C:\work\new";
            slotB.SavedWorkspaceConfirmed = true;

            var storedOk = store.TryStoreSlotInBack(slotB, out var placed);
            return storedOk
                && placed is not null
                && placed.Index == 3
                && placed.PanelTitle == "NewProj"
                && store.StoredPanels[0].IsReserved
                && store.StoredPanels[0].ReservedBySlotName == "D";
        }, failures);

        Verify("同カテゴリー内で元の席を失ったプロジェクトを戻すとき、他人の予約席を避けてカテゴリー内の純粋な空きへ入る", (store, stateDir) =>
        {
            // 行 1〜2（1〜10）を「メイン開発アプリ」にする
            store.RenameStoredPanelPage(store.StoredPanelPages[0], "メイン開発アプリ");
            store.RenameStoredPanelPage(store.StoredPanelPages[2], "クリエイティブ");

            // 1 番をスロット D へ、2 番をスロット B へ出す
            store.StoredPanels[0].LoadFrom("ProjD", @"C:\work\d", "vscode");
            store.StoredPanels[1].LoadFrom("ProjB", @"C:\work\b", "vscode");
            var slotD = store.Slots[3];
            var slotB = store.Slots[1];
            slotD.ClearAssignedPanel();
            slotB.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[0], slotD, out _);
            store.TryShowStoredPanel(store.StoredPanels[1], slotB, out _);

            // 2 番が別カードで埋まり、3 番が純粋な空き、1 番は D の予約席
            store.StoredPanels[1].LoadFrom("Blocker", @"C:\work\blocker", "vscode");

            var storedBack = store.TryStoreSlotInBack(slotB, out var placed);
            return storedBack
                && placed is not null
                && placed.Index == 3
                && placed.PanelTitle == "ProjB"
                && store.StoredPanels[0].IsReserved
                && store.StoredPanels[0].ReservedBySlotName == "D";
        }, failures);

        Verify("予約席へ別カードをドラッグ移動して埋めると、元の持ち主は同じカテゴリー内の純粋な空きへ戻る", (store, stateDir) =>
        {
            // 行 1〜2（1〜10）を「メイン開発アプリ」、行 3〜（11〜50）を「クリエイティブ」
            store.RenameStoredPanelPage(store.StoredPanelPages[0], "メイン開発アプリ");
            store.RenameStoredPanelPage(store.StoredPanelPages[2], "クリエイティブ");

            // 1 番（D）、7 番（B）を表へ出して予約状態にし、2〜6 番は埋めて 8 番を純粋な空きにする
            store.StoredPanels[0].LoadFrom("CodeHub", @"C:\work\codehub", "vscode");
            store.StoredPanels[6].LoadFrom("FleetSim", @"C:\work\fleetsim", "vscode");
            for (var i = 1; i <= 5; i++)
            {
                store.StoredPanels[i].LoadFrom($"App{i + 1}", $@"C:\work\app-{i + 1}", "vscode");
            }
            store.StoredPanels[14].LoadFrom("VoiceApp", @"C:\work\voice", "vscode"); // 15 番

            var slotD = store.Slots[3];
            var slotB = store.Slots[1];
            slotD.ClearAssignedPanel();
            slotB.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[0], slotD, out _);
            store.TryShowStoredPanel(store.StoredPanels[6], slotB, out _);

            // 15 番を予約席の 1 番へ明示的に移動して埋める
            var moved = store.TryMoveStoredPanelInOverview(store.StoredPanels[14], store.StoredPanels[0], out var swapped);
            var afterMove = moved && !swapped
                && store.StoredPanels[0].PanelTitle == "VoiceApp"
                && !store.StoredPanels[0].IsReserved
                && slotD.ReturnStoredIndex is null
                && slotD.ReturnSectionHeader == "メイン開発アプリ";

            // スロット D を控えに戻すと、7 番（B の予約席）を避けて同じカテゴリー内の 8 番へ戻る
            var storedBack = store.TryStoreSlotInBack(slotD, out var placedD);
            var returnedToCategory = storedBack
                && placedD is not null
                && placedD.Index == 8
                && placedD.PanelTitle == "CodeHub"
                && store.StoredPanels[6].IsReserved
                && store.StoredPanels[6].ReservedBySlotName == "B";

            return afterMove && returnedToCategory;
        }, failures);

        Verify("区切り線へのドロップでも予約席を避けて純粋な空きへ入る", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[3], "仕事"); // 行 4〜10（16〜50）
            store.StoredPanels[15].LoadFrom("ReservedWork", @"C:\work\res", "vscode"); // 16 番
            var slotA = store.Slots[0];
            slotA.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[15], slotA, out _);

            var incoming = store.StoredPanels[0];
            incoming.LoadFrom("Incoming", @"C:\work\in", "vscode");

            var moved = store.TryMoveStoredPanelToPage(incoming, store.StoredPanelPages[3], out var target, out var swapped);
            return moved && !swapped
                && target is not null
                && target.Index == 17
                && target.PanelTitle == "Incoming"
                && store.StoredPanels[15].IsReserved;
        }, failures);

        Verify("予約の解除で予約表示だけが外れカテゴリー記憶は残ること・予約確認UI構成が正しいこと", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[0], "メイン開発アプリ");
            store.StoredPanels[0].LoadFrom("CodeHub", @"C:\work\codehub", "vscode");
            var slotD = store.Slots[3];
            slotD.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[0], slotD, out _);

            var released = store.ReleaseStoredSlotReservation(store.StoredPanels[0]);
            var repoRoot = FindRepoRoot();
            var mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml"));
            var mainCs = File.ReadAllText(Path.Combine(repoRoot, "src", "TurtleAIQuartetHub.Panel", "MainWindow.xaml.cs"));

            return released
                && !store.StoredPanels[0].IsReserved
                && slotD.ReturnStoredIndex is null
                && slotD.ReturnSectionHeader == "メイン開発アプリ"
                && mainXaml.Contains("x:Name=\"ReservedDashRect\"", StringComparison.Ordinal)
                && mainXaml.Contains("Binding=\"{Binding IsReserved}\" Value=\"True\"", StringComparison.Ordinal)
                && mainXaml.Contains("x:Name=\"ReservedSlotConfirmOverlay\"", StringComparison.Ordinal)
                && mainCs.Contains("if (targetPanel.IsReserved)", StringComparison.Ordinal)
                && mainCs.Contains("ShowReservedSlotConfirmDialogForMove(sourcePanel, targetPanel);", StringComparison.Ordinal);
        }, failures);

        Verify("戻り先記憶の無い表スロットを控えと入れ替えても、押し出された側は取り出した席にも他人の予約席にも入らない", (store, stateDir) =>
        {
            // 1 番: 埋まり、2 番: スロット B の予約席、3 番: これから D へ出す TargetX、4 番以降: 空き
            store.StoredPanels[0].LoadFrom("Filled1", @"C:\work\filled1", "vscode");
            store.StoredPanels[1].LoadFrom("BProj", @"C:\work\bproj", "vscode");
            store.StoredPanels[2].LoadFrom("TargetX", @"C:\work\targetx", "vscode");

            var slotB = store.Slots[1];
            slotB.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[1], slotB, out _);

            // スロット D には控えを経由せず直接開いたプロジェクト（戻り先記憶なし）
            var slotD = store.Slots[3];
            slotD.ClearAssignedPanel();
            slotD.PanelTitle = "DirectProj";
            slotD.Path = slotD.SavedWorkspacePath = @"C:\work\direct";
            slotD.SavedWorkspaceConfirmed = true;

            var shown = store.TryShowStoredPanel(store.StoredPanels[2], slotD, out var swapped, out var returned);
            var afterSwap = shown && swapped
                && returned is not null && returned.Index == 4 && returned.PanelTitle == "DirectProj"
                && !store.StoredPanels[2].HasContent
                && store.StoredPanels[2].IsReserved && store.StoredPanels[2].ReservedBySlotName == "D"
                && store.StoredPanels[1].IsReserved && store.StoredPanels[1].ReservedBySlotName == "B"
                && slotD.ReturnStoredIndex == 3;

            // D・B を控えへ戻すと、それぞれ予約していた元の席へ帰る
            var storedD = store.TryStoreSlotInBack(slotD, out var placedD);
            var storedB = store.TryStoreSlotInBack(slotB, out var placedB);
            return afterSwap
                && storedD && placedD is not null && placedD.Index == 3 && placedD.PanelTitle == "TargetX"
                && storedB && placedB is not null && placedB.Index == 2 && placedB.PanelTitle == "BProj";
        }, failures);

        Verify("元の席を失った表スロットを同じ行の控えと入れ替えても、取り出した席は奪わず予約席として残る", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[0], "メイン開発アプリ");
            // 行 1: 1 番 Row1、2 番 TargetX、3 番 OriginalY、4 番 空き、5 番 Row5
            store.StoredPanels[0].LoadFrom("Row1", @"C:\work\row1", "vscode");
            store.StoredPanels[1].LoadFrom("TargetX", @"C:\work\targetx", "vscode");
            store.StoredPanels[2].LoadFrom("OriginalY", @"C:\work\originaly", "vscode");
            store.StoredPanels[4].LoadFrom("Row5", @"C:\work\row5", "vscode");
            store.StoredPanels[12].LoadFrom("Mover", @"C:\work\mover", "vscode");

            var slotD = store.Slots[3];
            slotD.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[2], slotD, out _);

            // 予約席の 3 番へ別カードを確認のうえ移して埋める（D は番号の記憶を失い、カテゴリー記憶だけが残る）
            store.TryMoveStoredPanelInOverview(store.StoredPanels[12], store.StoredPanels[2], out _);

            // 2 番の TargetX を D へ表示（入れ替え）
            var shown = store.TryShowStoredPanel(store.StoredPanels[1], slotD, out var swapped, out var returned);
            var afterSwap = shown && swapped
                && returned is not null && returned.Index == 4 && returned.PanelTitle == "OriginalY"
                && !store.StoredPanels[1].HasContent
                && store.StoredPanels[1].IsReserved && store.StoredPanels[1].ReservedBySlotName == "D"
                && slotD.ReturnStoredIndex == 2;

            var storedBack = store.TryStoreSlotInBack(slotD, out var placed);
            return afterSwap
                && storedBack && placed is not null && placed.Index == 2 && placed.PanelTitle == "TargetX"
                && store.StoredPanels[2].PanelTitle == "Mover"
                && store.StoredPanels[3].PanelTitle == "OriginalY";
        }, failures);

        Verify("控えへ戻すとき、元のカテゴリーに予約席しか空いていなければ、他人の予約席ではなく別の純粋な空きへ入る", (store, stateDir) =>
        {
            store.RenameStoredPanelPage(store.StoredPanelPages[0], "メイン開発アプリ"); // 行 1（1〜5）
            store.RenameStoredPanelPage(store.StoredPanelPages[1], "その他");         // 行 2〜（6〜50）
            for (var i = 0; i < 5; i++)
            {
                store.StoredPanels[i].LoadFrom($"Main{i + 1}", $@"C:\work\main-{i + 1}", "vscode");
            }
            store.StoredPanels[12].LoadFrom("Mover", @"C:\work\mover", "vscode");

            var slotB = store.Slots[1];
            var slotD = store.Slots[3];
            slotB.ClearAssignedPanel();
            slotD.ClearAssignedPanel();
            store.TryShowStoredPanel(store.StoredPanels[0], slotB, out _); // 1 番は B の予約席
            store.TryShowStoredPanel(store.StoredPanels[2], slotD, out _); // 3 番は D の予約席

            // D の予約席（3 番）を別カードで埋める → メイン開発アプリで空いているのは B の予約席（1 番）だけ
            store.TryMoveStoredPanelInOverview(store.StoredPanels[12], store.StoredPanels[2], out _);

            var storedBack = store.TryStoreSlotInBack(slotD, out var placed);
            return storedBack
                && placed is not null && placed.Index == 6 && placed.PanelTitle == "Main3"
                && !store.StoredPanels[0].HasContent
                && store.StoredPanels[0].IsReserved && store.StoredPanels[0].ReservedBySlotName == "B";
        }, failures);

        Verify("控え一覧に他の空きが 1 つも無いときだけ、入れ替えで取り出した席へ押し出された側が入り、番号の記憶は残さない", (store, stateDir) =>
        {
            for (var i = 0; i < store.StoredPanels.Count; i++)
            {
                store.StoredPanels[i].LoadFrom($"Full{i + 1}", $@"C:\work\full-{i + 1}", "vscode");
            }

            var slotD = store.Slots[3];
            slotD.ClearAssignedPanel();
            slotD.PanelTitle = "DirectProj";
            slotD.Path = slotD.SavedWorkspacePath = @"C:\work\direct";
            slotD.SavedWorkspaceConfirmed = true;

            var shown = store.TryShowStoredPanel(store.StoredPanels[9], slotD, out var swapped, out var returned);
            return shown && swapped
                && returned is not null && returned.Index == 10 && returned.PanelTitle == "DirectProj"
                && slotD.PanelTitle == "Full10"
                && slotD.ReturnStoredIndex is null
                && slotD.ReturnSectionStartPageIndex == 1
                && !store.StoredPanels.Any(panel => panel.IsReserved);
        }, failures);
    }

    private static void VerifyStatic(string name, Func<bool> assertion, List<string> failures)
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

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "TurtleAIQuartetHub.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("TurtleAIQuartetHub.sln が見つかりません。");
    }

    private static void Verify(string name, Func<StatusStore, string, bool> assertion, List<string> failures)
    {
        var stateDirectory = Path.Combine(Path.GetTempPath(), "TurtleStoredSectionReturnTests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stateDirectory);
            var store = new StatusStore(new AppConfig { StateDirectory = stateDirectory });
            if (!assertion(store, stateDirectory))
            {
                failures.Add(name);
            }
        }
        catch (Exception ex)
        {
            failures.Add($"{name}: {ex.Message}");
        }
        finally
        {
            if (Directory.Exists(stateDirectory))
            {
                Directory.Delete(stateDirectory, recursive: true);
            }
        }
    }
}
