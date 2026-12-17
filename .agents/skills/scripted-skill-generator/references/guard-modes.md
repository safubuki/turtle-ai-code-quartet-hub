# ガード条件の設計と再検証

条件を増やす前に、失敗した実例と、似ているが許容すべき反例を一組用意する。例外がある場合は対象を分ける。定義が固まらない段階では比較材料だけを保存する。

| モード | 適用する状況 | 実行時の扱い |
|---|---|---|
| require | 仕様・単位・範囲に根拠があり、違反を再現できる | min 以上、max 以下。片方だけでもよい。境界を含む |
| observe | 測定は再現可能だが、合否は条件に左右される | 数値を提示し needs_review に残す。閾値は禁止 |
| review | 美観、自然さ、意図、適用範囲の妥当性など | 数値を要求せず needs_review に残す。比較資料と判断理由を別途記録 |

## 最小例

以下の値は水平な梁の検査例。坂道や勾配を設けた部材には転用しない。

references/guards.json

~~~json
{
  "profile": "level-beam",
  "revision": 1,
  "rules": [
    {"id":"rise","mode":"require","scope":"水平指定の梁","reason":"図面の許容差","revisit":"設計変更時","unit":"mm","source":"両端の世界座標の高低差の絶対値","min":0,"max":1},
    {"id":"brightness","mode":"observe","scope":"同じ露出で撮影した壁","reason":"夜と昼で適正値が違う","revisit":"露出や表示変換の変更時","unit":"relative","source":"固定領域の線形輝度の中央値"},
    {"id":"mood","mode":"review","scope":"街並み","reason":"経年表現は演出意図に依存","revisit":"参考写真の変更時"}
  ]
}
~~~

facts.json

~~~json
{"profile":"level-beam","revision":1,"values":{"rise":{"unit":"mm","value":1},"brightness":{"unit":"relative","value":0.13}}}
~~~

スキルのディレクトリで実行する。Windows は python、Linux は python3 等、利用できる Python 3 を選ぶ。

~~~text
python scripts/guard_check.py --rules references/guards.json --dry-run
python scripts/guard_check.py --rules references/guards.json --facts facts.json
~~~

検証用データでは rise を 1.01 に変えて違反、値の削除や単位の変更で入力不備を確認する。本番では計測スクリプトが facts を生成する。AI が測定値を推測したり、結果を通す目的で条件を書き換えたりしない。対象が消失したら計測側で明示する。対象の存在が必要なら件数を独立の require にする。正当に空の集計は 0 を許容する。

- 終了 0 は指定された機械条件の違反なし。実測なしの dry-run や、review だけの契約で品質の合格を宣言しない。
- 終了 1 は条件違反。failed と実測値を確認し、原因を直して再計測する。
- 終了 2 は欠測、単位や版の違い、想定外の項目、JSON 重複キー等の入力不備。不足をゼロで埋めない。
- 判定器は source の処理や任意コマンドを実行しない。入力の出所、対象選択、撮影条件、計測自体の正しさは別途テストする。

## 見直し

profile は適用対象の識別子。別案件では別の識別子を選ぶ。同じ対象で定義、単位、対象抽出、許容差を変えたら revision を増やし、変更理由と過去の失敗例・反例を残す。古い計測値の版だけを更新せず、新条件で再計測する。誤検出なら適用範囲を再検討し、合否の根拠が薄れた条件は observe に戻す。測定不能な項目は review に戻す。
