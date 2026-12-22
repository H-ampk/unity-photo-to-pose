# 姿勢推定のJSON契約 v1

単一人物の推定結果をPythonからUnityに渡し、検証済みの33点だけを回転計算に使う。

## 通信と責務

- Python（#7）は標準出力にUTF-8のJSONを1件だけ書く。成功は終了コード0、失敗は非ゼロ。診断は標準エラーに分け、画像、パス、生のJSONをログに残さない。非有限値は出力しない（Pythonでは `allow_nan=False`）。
- Unity（#8）の `PoseEstimator.TryParse` は文字列を検証する。成功時のみ true と読み取り専用の PoseData を返し、errorCode は null。失敗時は false、pose は null。既知の失敗はそのコードを返し、契約違反はUnity内部専用の `INVALID_RESPONSE` とする。
- #10 はUTF-8の復号と終了コードの照合を担当する。終了コードと形式が矛盾した場合も結果を破棄する。

## JSONスキーマ

ルートは次の2形式のどちらか。表の該当項目はすべて必須。キーは大文字小文字を区別し順不同。追加キー、重複、null、数値文字列、コメント、末尾カンマ、後続の空白以外のデータを禁止する。

|形式|フィールド|型と制約|
|---|---|---|
|共通|schemaVersion|整数リテラル 1|
|成功のみ|worldLandmarks|下表の順序で33個のオブジェクトを格納した配列|
|各点|x, y, z|メートル単位の有限数。Unityのfloat範囲内。負値、0、小数、指数表記を許可|
|各点|visibility|数値 0〜1（両端を含む）。遮蔽などを考慮した見えやすさ|
|各点|presence|数値 0〜1（両端を含む）。画面内にその点が存在する確からしさ|
|失敗のみ|errorCode|下記3種類の文字列のいずれか|

[MediaPipeの定義](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/framework/formats/landmark.proto)ではスコアの表現はモデルに依存する。v1では両方とも確率スケールを要求し、欠損を0で補わない。Unityでは座標と信頼度の範囲をJSONの数値リテラルで検査してから、doubleを経由してfloatに変換する。非ゼロ値が変換で0になる場合は拒否する。

Unity配布のNewtonsoft.Jsonを使い、キーの有無、数値型、重複を検査する。JsonUtilityの既定値では欠損と0を区別できない。Json.NETが許容する拡張構文を除くため、字句をv1で使うものに限定し、構造の解析はライブラリに任せる。

## 成功例（合成データ）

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

## エラーレスポンス

```json
{"schemaVersion":1,"errorCode":"NO_PERSON"}
```

- `NO_PERSON` は人物を検出できない場合。
- `INVALID_IMAGE` は画像が破損しているなど、入力を読み込めない場合。
- `MODEL_ERROR` はモデルの読み込みや推論に失敗した場合。

## 拒否する例

点数不足、成功と失敗の混在、キー重複の順。各行は独立した入力。

```text
{"schemaVersion":1,"worldLandmarks":[]}
{"schemaVersion":1,"errorCode":"NO_PERSON","worldLandmarks":[]}
{"schemaVersion":1,"schemaVersion":1,"errorCode":"MODEL_ERROR"}
```

## 世界座標とUnityへの変換

[公式グラフのWORLD_LANDMARKS](https://github.com/google-ai-edge/mediapipe/blob/master/mediapipe/modules/pose_landmark/pose_landmark_cpu.pbtxt)では左右の股関節の中点が原点で、1.0は推定距離1 mを表す。カメラからの絶対距離や画素数は表さない。

[Pose Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/pose_landmarker/python) の pose_world_landmarks をそのまま渡す。確認した資料では世界座標の +X が画像の右か左か、+Y が上か下か、+Z が手前か奥かは確定できない。正規化画像座標の説明を流用しない。#12 では片腕を上げて前に伸ばすなど非対称の姿勢で、被写体の左右、鏡像、上下、奥行きを確認し、Unityの +X 右、+Y 上、+Z 前への変換とルートの向きを決める。低信頼度や長さゼロの方向は回転計算から除く。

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
