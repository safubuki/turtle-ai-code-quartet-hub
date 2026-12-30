# ダイアログとポップアップ（標準の見た目で出さない）

確認・お知らせ・一覧・吹き出しは、**OS やブラウザの標準の見た目のまま出さない**。画面をどれだけ整えても、確認の瞬間だけ灰色の標準ダイアログが出ると、そこで作りかけに見える。文言も「はい / いいえ」に縛られ、何が起きるかを伝えられない。

## 使わないもの・代わりに使うもの

| 標準のもの | 代わり |
|---|---|
| Web の `alert()` / `confirm()` / `prompt()` | `<dialog>` + `showModal()`（`assets/base.css` の `.dialog`）。完了の知らせはトースト |
| WPF / WinForms の `MessageBox.Show` | 自前のダイアログ窓（下の WPF の節） |
| Electron の `dialog.showMessageBox` | 画面内の `<dialog>` |
| tkinter の `messagebox` | アプリの配色で作った `Toplevel` |
| 標準の見た目の一覧（コンボボックス）・吹き出し（ToolTip）・右クリックメニュー | 同じ配色のテンプレートを、アプリ全体の既定スタイルとして 1 か所で定義する |

**標準のままでよいもの**：ファイルを選ぶ・保存する窓、印刷、OS の権限の確認（利用者が使い慣れていて、OS が安全を担保している）。画面の部品そのものが壊れたときの最後の知らせ。

残す場合は、理由と一緒に `ux-audit: allow-native-dialog` と書いたコメントを、同じ行か直前の 3 行以内に付ける。

## 出す前に決めること

1. **本当に止める必要があるか。** 取り消せる操作は止めずに実行し、「元に戻す」を出す。毎回出る確認は読まれなくなる
2. **失うものがあるときだけ確認する。** 保存・書き出しが済んでいれば聞かない
3. **読んで閉じるだけの知らせ** は、画面の中の表示かトーストで足りないかを先に考える

## カードの組み立て

上から順に置く。いらない段は省く。

| 段 | 内容 | 例 |
|---|---|---|
| 印 | 角丸の四角に線のアイコン。注意は琥珀、失敗は赤、質問と知らせはアクセント色 | 三角に「!」 |
| 見出し | **押した結果が分かる問い**。15px・太字 | 「この録画を消して撮り直しますか？」 |
| 補足 | 今の状態を 1 文 | 「この録画はまだ書き出していません。」 |
| 枠 | 失うもの・原因・次にすること。ここだけ囲んで読み飛ばしを防ぐ | 「撮り直すと、この録画は消えて、元に戻せません。」 |
| ボタン | 右下に並べる。左が戻る、右が進む | 「編集に戻る」「消して撮り直す」 |

- **ボタンには、押すと起きることを書く。** 「はい / いいえ」「OK / キャンセル」は、見出しを読み直さないと選べない
- 同じ確認でも、押した入口に合わせて文言を変える（「×」なら「閉じますか」、「撮り直す」なら「撮り直しますか」）
- 失敗の知らせは「できませんでした」＋「何が残っているか・次に何ができるか」＋原因の順
- 幅は 370〜420px。カードの枠線と面はアプリの配色のまま。**赤系は、元に戻せない進むボタンだけ** に使い、カード全体を赤くしない
- 後ろが大きな画面なら、その画面全体を暗くして確認中だと分かるようにする。小さなバーの上なら、暗くせず中央に重ねて画面内に収める

## キーボードと読み上げ

- 開いたら中のボタンへフォーカスを移し、閉じたら元のボタンへ戻す。フォーカスの輪は必ず見えるようにする
- **元に戻せない操作では、最初のフォーカスを「戻る」側に置く。** 勢いで Enter を押しても何も失わない
- Esc は「戻る」と同じ扱い
- Web は `aria-labelledby` で見出しを、WPF は `AutomationProperties.Name` を付ける

## 押すと開く小さな画面（設定・メニュー）

- **同じボタンで開閉し、欄外を押しても閉じる。** 開いている間はボタンを選択中の色にする
- 欄外クリックで閉じる部品（WPF の `Popup StaysOpen="False"` など）は、開いている間にボタンを押すと「欄外クリックで閉じる → 続くクリックで開き直す」となり、閉じられなくなる。**まだ開いている「押した時点」で見分けておき、続くクリックでは開かない**（閉じた後ではマウスの位置を確かめられない）
- 本物のマウスで、開く・もう一度押して閉じる・欄外で閉じる、の 3 つを確かめる。プログラムからのクリックでは、この不具合は再現しない

## デスクトップアプリ（WPF）で作るとき

```xml
<Window WindowStyle="None" AllowsTransparency="True" Background="Transparent" ResizeMode="NoResize"
        SizeToContent="WidthAndHeight" ShowInTaskbar="False" WindowStartupLocation="Manual">
  <Grid>
    <Border x:Name="Scrim" Visibility="Collapsed" Background="#B0090D0B"/>      <!-- 大きい窓の上だけで使う -->
    <Border Width="404" Margin="16" Padding="20,18" CornerRadius="13"
            Background="{StaticResource Surface}" BorderBrush="{StaticResource Accent}" BorderThickness="1.2">
      <!-- 印と見出し／補足／枠／ボタン -->
    </Border>
  </Grid>
</Window>
```

```csharp
/// ConfirmText は「はい」ではなく、押すと起きること。CancelText が null なら、読んで閉じるだけの知らせ
internal sealed record DialogContent(string Heading, string Message, string? Detail = null,
    string ConfirmText = "閉じる", string? CancelText = null, bool IsDestructive = false);

if (!AppDialog.Show(this, new DialogContent("この録画を消して撮り直しますか？", "この録画はまだ書き出していません。",
        "撮り直すと、この録画は消えて、元に戻せません。", "消して撮り直す", "編集に戻る", IsDestructive: true))) return;
```

- 呼び出しは 1 つの関数に集める。テストで答えを差し替えられるよう、確認の部分は関数（`Func<DialogContent, bool>`）として渡せるようにする
- `CenterOwner` は画面の外へはみ出すことがある。親の中央を計算し、作業領域の中へ収める
- 一覧（`ComboBox`）のテンプレートを自作したら、選択中の表示に `ContentTemplateSelector="{TemplateBinding ItemTemplateSelector}"` を渡す。忘れると `DisplayMemberPath` が効かず、`MicrophoneDeviceInfo { … }` のような内部の名前が出る
- 録画・画面共有のアプリでは、その間に出すダイアログを取り込みの対象から外す

## 最前面の表示とプレビューの落とし穴

- **「最前面」に設定した窓どうしは、後から触った方が手前に来る。** カウントダウンのように必ず見せたいものは、出すたびに一番手前へ出し直す（`SetWindowPos(HWND_TOPMOST, … SWP_NOACTIVATE)`）
- **動画や動きの多い画面を、透明な窓（`AllowsTransparency="True"`）や、全体に影の効果を付けた枠の中に置かない。** 毎コマ窓全体を描き直すことになる（実測で、影と透明をやめると描き替えが毎秒 24 回から 56 回に増えた）。影と角の丸みは OS に任せる（`WindowChrome` と `DWMWA_WINDOW_CORNER_PREFERENCE`）

## 根拠

| 主張 | 確度 | 出典 |
|---|---|---|
| 確認ダイアログは多用すると読まれなくなる。何に同意するのかを具体的に書き、「はい」を既定にしない | **実務指針（UX 研究機関の記事）** | NN/g「Confirmation Dialogs Can Prevent User Errors — If Not Overused」https://www.nngroup.com/articles/confirmation-dialog/ |
| 確定ボタンの文言を工夫すれば、多くの場合は確認の意図が伝わる | **実務指針（OS 提供元）** | Microsoft「Confirmations」https://learn.microsoft.com/windows/win32/uxguide/mess-confirm |
| 標準の見た目が作りかけに見える、開閉ボタンの開き直し、最前面どうしの重なり順、透明な窓での描画の遅れ | **実機検証** | Turtle Movie Capture / Quartet Hub で実際に起き、直して確かめたこと |
