# 姿勢推定のJSON契約 v1 / v2

単一人物の推定結果をPythonからUnityに渡し、世界座標を回転計算に、画像座標をプレビュー描画に使う。

## 通信と責務

- Python（#7）は標準出力にUTF-8のJSONを1件だけ書く。成功は終了コード0、失敗は非ゼロ。診断は標準エラーに分け、画像、パス、生のJSONをログに残さない。非有限値は出力しない（Pythonでは `allow_nan=False`）。
- Unity（#8）の `PoseEstimator.TryParse` は文字列を検証する。成功時のみ true と読み取り専用の PoseData を返し、errorCode は null。失敗時は false、pose は null。既知の失敗はそのコードを返し、契約違反はUnity内部専用の `INVALID_RESPONSE` とする。
- #10 はUTF-8の復号と終了コードの照合を担当する。終了コードと形式が矛盾した場合も結果を破棄する。Unity からの起動は `--schema-version 2` を明示指定する。

## バージョン選択

| CLI | 成功時の座標 | Unity の HasImageLandmarks |
|---|---|---|
| 省略または `--schema-version 1` | worldLandmarks のみ | false（ImageLandmarks は null） |
| `--schema-version 2` | worldLandmarks と imageLandmarks | true |

```powershell
python Python~/estimate_pose.py --image sample.jpg --model pose_landmarker_full.task --schema-version 2
```

既存の呼び出しでは v1 のキーとエラー形式を維持する。v1 は画像座標を要求せず、v1 に画像座標を追加した応答は拒否する。v2 は1回の detect から同一人物の pose_world_landmarks[0] と pose_landmarks[0] を取得する。両配列とも下表の MediaPipe 順で、同じ添字が同じ関節を指す。

版指定は文字列 1 または 2 のいずれか1回だけを許可する。未知の版、値なし、空文字、重複指定は推論前に v1 の INVALID_IMAGE と非ゼロ終了で拒否する。版を確定できた場合、未知の引数と画像指定不備にはその版の INVALID_IMAGE、モデル指定不備には MODEL_ERROR を返す。新しいエラーコードは追加しない。

## JSONスキーマ

ルートは次の2形式のどちらか。表の該当項目はすべて必須。キーは大文字小文字を区別し順不同。追加キー、重複、null、数値文字列、コメント、末尾カンマ、後続の空白以外のデータを禁止する。

|形式|フィールド|型と制約|
|---|---|---|
|共通|schemaVersion|整数リテラル 1 または 2|
|成功のみ|worldLandmarks|下表の順序で33個のオブジェクトを格納した配列|
|v2 成功のみ|imageLandmarks|下表の順序で33個のオブジェクトを格納した配列|
|画像の各点|x, y|正規化した有限数。Unity の float 範囲内。z は含めない|
|世界の各点|x, y, z|メートル単位の有限数。Unityのfloat範囲内。負値、0、小数、指数表記を許可|
|各点|visibility|数値 0〜1（両端を含む）。遮蔽などを考慮した見えやすさ|
|各点|presence|数値 0〜1（両端を含む）。画面内にその点が存在する確からしさ|
|失敗のみ|errorCode|下記3種類の文字列のいずれか|

[MediaPipeの定義](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/framework/formats/landmark.proto)ではスコアの表現はモデルに依存する。両版で両方とも確率スケールを要求し、欠損を0で補わない。Unityでは座標と信頼度の範囲をJSONの数値リテラルで検査してから、doubleを経由してfloatに変換する。非ゼロ値が変換で0になる場合は拒否する。

Unity配布のNewtonsoft.Jsonを使い、キーの有無、数値型、重複を検査する。JsonUtilityの既定値では欠損と0を区別できない。Json.NETが許容する拡張構文を除くため、字句を両版で使うものに限定し、構造の解析はライブラリに任せる。

## 画像座標と骨格表示

EXIF 補正後の画像の左上が原点。右向きの x を幅、下向きの y を高さで正規化する。再回転は行わない。0〜1 の外側の値もそのまま配列に保持する。削除やクランプはしない。アスペクト比を保った画像の表示矩形を基準に、左端 + x × 表示幅、上端 + y × 表示高さへ写す。余白は含めない。

画像側の `min(visibility, presence)` が 0.5 以上かつ x, y がともに 0〜1（両端を含む）なら表示する。非表示の点につながる線は描かない。世界座標やその信頼度から画像座標を推測しない。

`PoseEditorWindow.TrySetPoseResponse` は検証済みの v2 を既存の描画処理に渡す。v1、エラー、検証失敗、画像変更・解除、終了時はクリアする。プロセス失敗で応答がない場合は null を渡す。#14 では現在の画像に対応する応答だけを渡す。

## v1 成功例（合成データ）

```json
{
  "schemaVersion": 1,
  "worldLandmarks": [
    {"x":0,"y":-0.46,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.44,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.42,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.4,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.38,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.36,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.34,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.32,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.3,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.28,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.26,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.24,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.22,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.2,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.18,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.16,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.14,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.12,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.1,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.08,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.06,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.04,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.02,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.02,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.04,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.06,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.08,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.1,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.12,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.14,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.16,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.18,"z":-0.05,"visibility":0.98,"presence":0.99}
  ]
}
```

## v2 成功例（合成データ）

添字17、18は画像外、31は低信頼度のため描画しない。

```json
{
  "schemaVersion": 2,
  "worldLandmarks": [
    {"x":0,"y":-0.46,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.44,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.42,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.4,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.38,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.36,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.34,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.32,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.3,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.28,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.26,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.24,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.22,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.2,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.18,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.16,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.14,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.12,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.1,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.08,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.06,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":-0.04,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":-0.02,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.02,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.04,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.06,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.08,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.1,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.12,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.14,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":0.12,"y":0.16,"z":-0.05,"visibility":0.98,"presence":0.99},
    {"x":-0.12,"y":0.18,"z":-0.05,"visibility":0.98,"presence":0.99}
  ],
  "imageLandmarks": [
    {"x":0.5,"y":0.1,"visibility":0.98,"presence":0.99},
    {"x":0.52,"y":0.09,"visibility":0.98,"presence":0.99},
    {"x":0.53,"y":0.09,"visibility":0.98,"presence":0.99},
    {"x":0.54,"y":0.09,"visibility":0.98,"presence":0.99},
    {"x":0.48,"y":0.09,"visibility":0.98,"presence":0.99},
    {"x":0.47,"y":0.09,"visibility":0.98,"presence":0.99},
    {"x":0.46,"y":0.09,"visibility":0.98,"presence":0.99},
    {"x":0.56,"y":0.1,"visibility":0.98,"presence":0.99},
    {"x":0.44,"y":0.1,"visibility":0.98,"presence":0.99},
    {"x":0.52,"y":0.13,"visibility":0.98,"presence":0.99},
    {"x":0.48,"y":0.13,"visibility":0.98,"presence":0.99},
    {"x":0.64,"y":0.25,"visibility":0.98,"presence":0.99},
    {"x":0.36,"y":0.25,"visibility":0.98,"presence":0.99},
    {"x":0.8,"y":0.3,"visibility":0.98,"presence":0.99},
    {"x":0.2,"y":0.3,"visibility":0.98,"presence":0.99},
    {"x":0.96,"y":0.28,"visibility":0.98,"presence":0.99},
    {"x":0.04,"y":0.28,"visibility":0.98,"presence":0.99},
    {"x":1.01,"y":0.27,"visibility":0.98,"presence":0.99},
    {"x":-0.01,"y":0.27,"visibility":0.98,"presence":0.99},
    {"x":0.99,"y":0.26,"visibility":0.98,"presence":0.99},
    {"x":0.01,"y":0.26,"visibility":0.98,"presence":0.99},
    {"x":0.98,"y":0.29,"visibility":0.98,"presence":0.99},
    {"x":0.02,"y":0.29,"visibility":0.98,"presence":0.99},
    {"x":0.58,"y":0.52,"visibility":0.98,"presence":0.99},
    {"x":0.42,"y":0.52,"visibility":0.98,"presence":0.99},
    {"x":0.6,"y":0.72,"visibility":0.98,"presence":0.99},
    {"x":0.4,"y":0.72,"visibility":0.98,"presence":0.99},
    {"x":0.62,"y":0.92,"visibility":0.98,"presence":0.99},
    {"x":0.38,"y":0.92,"visibility":0.98,"presence":0.99},
    {"x":0.61,"y":0.95,"visibility":0.98,"presence":0.99},
    {"x":0.39,"y":0.95,"visibility":0.98,"presence":0.99},
    {"x":0.67,"y":0.97,"visibility":0.49,"presence":0.99},
    {"x":0.33,"y":0.97,"visibility":0.98,"presence":0.99}
  ]
}
```

## エラーレスポンス

両版とも schemaVersion と errorCode のみを返す。

```json
{"schemaVersion":2,"errorCode":"NO_PERSON"}
```

```json
{"schemaVersion":1,"errorCode":"NO_PERSON"}
```

- `NO_PERSON` は人物を検出できない場合。
- `INVALID_IMAGE` は画像が破損しているなど、入力を読み込めない場合。
- `MODEL_ERROR` はモデルの読み込みや推論に失敗した場合。v2 で片方の配列だけが空、点数や数値が不正な場合も含む。

## 拒否する例

点数不足、成功と失敗の混在、キー重複、v2 の形式混在の順。各行は独立した入力。

```text
{"schemaVersion":1,"worldLandmarks":[]}
{"schemaVersion":1,"errorCode":"NO_PERSON","worldLandmarks":[]}
{"schemaVersion":1,"schemaVersion":1,"errorCode":"MODEL_ERROR"}
{"schemaVersion":2,"errorCode":"NO_PERSON","imageLandmarks":[]}
```

## 世界座標とUnityへの変換

[公式グラフのWORLD_LANDMARKS](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/modules/pose_landmark/pose_landmark_cpu.pbtxt)では左右の股関節の中点が原点で、1.0は推定距離1 mを表す。カメラからの絶対距離や画素数は表さない。

[Pose Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/pose_landmarker/python) の pose_world_landmarks をそのまま渡す。正規化画像座標の説明は流用しない。公開サンプル `pose.jpg` の実測では、世界座標の +X が被写体本人の左、+Y が下、鼻側の Z が負であった。Unity への座標変換は回転ではなく、詳細とルートの向きは [PoseRetargeting.md](PoseRetargeting.md) を参照。v1 と v2 の `worldLandmarks` は同じ配列順で、回転計算は画像座標を使わない。低信頼度や長さゼロの方向は回転計算から除く。

## [MediaPipeの配列順](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/tasks/python/vision/pose_landmarker.py)

|番号|名称|
|---:|---|
|0|NOSE|
|1|LEFT_EYE_INNER|
|2|LEFT_EYE|
|3|LEFT_EYE_OUTER|
|4|RIGHT_EYE_INNER|
|5|RIGHT_EYE|
|6|RIGHT_EYE_OUTER|
|7|LEFT_EAR|
|8|RIGHT_EAR|
|9|MOUTH_LEFT|
|10|MOUTH_RIGHT|
|11|LEFT_SHOULDER|
|12|RIGHT_SHOULDER|
|13|LEFT_ELBOW|
|14|RIGHT_ELBOW|
|15|LEFT_WRIST|
|16|RIGHT_WRIST|
|17|LEFT_PINKY|
|18|RIGHT_PINKY|
|19|LEFT_INDEX|
|20|RIGHT_INDEX|
|21|LEFT_THUMB|
|22|RIGHT_THUMB|
|23|LEFT_HIP|
|24|RIGHT_HIP|
|25|LEFT_KNEE|
|26|RIGHT_KNEE|
|27|LEFT_ANKLE|
|28|RIGHT_ANKLE|
|29|LEFT_HEEL|
|30|RIGHT_HEEL|
|31|LEFT_FOOT_INDEX|
|32|RIGHT_FOOT_INDEX|

## バージョン管理

未知の版は拒否する。フィールド追加、コード追加、順序・単位・意味の変更は新しい整数版として定義し、PythonとUnityの双方でサンプルとテストを更新してから切り替える。
