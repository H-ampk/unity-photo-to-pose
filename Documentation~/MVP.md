# v0.1.0 実装計画

各段階を機能ブランチとPRに分ける。以下は実装計画。環境の検証状況は [Setup.md](Setup.md) を参照。

## 1. Windows CPUで互換性を確認

[VRChat指定版](https://creators.vrchat.com/sdk/upgrade/current-unity-version/) の Unity 2022.3.22f1 を第一候補に、空プロジェクトでUPM導入、再起動、Editor専用コンパイルとEditModeテストの検出を確認する。確認後にmanifestの最低版を決める。

[Python環境要件](https://ai.google.dev/edge/mediapipe/solutions/setup_python) と [Windows用wheel](https://pypi.org/project/mediapipe/) を照合し、まずPython 3.11 x64の隔離環境でTasks APIを試す。モデルは別途用意し、ネットワークを切った状態でCPU推論を再現してからPython版、モデル版、requirements.txtの依存版を記録する。

## 2. 写真からJSONまで

estimate_pose.py はPNG/JPEGの単一人物をIMAGEモードで処理する。標準出力はUTF-8のJSON一件、診断は標準エラー。成功時は終了値0、schemaVersion 1、MediaPipe順のworldLandmarks 33点を返す。各点はメートル単位のx,y,zとvisibility,presenceを持つ。失敗時は非ゼロ終了とNO_PERSON、INVALID_IMAGE、MODEL_ERROR等のコードを返す。写真・パスをログに残さない。

PoseDataとPoseEstimatorは未知の版、欠損、点数違い、非有限値を拒否する。合成JSONで正常・異常をテストする。

## 3. Editorからの操作

PoseEditorWindowで画像選択・プレビュー、シーン内Animator指定、環境確認、推定、適用、リセット、進捗とエラー表示を接続する。画像変更、対象変更、設定変更、キャンセル、ウィンドウ終了時は古い推論要求と環境確認を無効化し、画像変更時は古い結果とTextureを破棄する。Domain Reload や再有効化のあとは checking などの一時的な実行状態を初期化し、古い非同期完了が新しい操作状態を上書きしない。対象変更で進行中の推定を捨てたときは画面に通知し、成功済みの画像由来ポーズは残す。アバター未選択でも推定と骨格プレビューは使える。

PythonRunnerはシェルを介さず引数を渡し、両出力を非同期に読む。日本語・空白パス、異常終了、キャンセル、タイムアウト、ウィンドウ終了時に応答性と子プロセス終了を確認する。画像コピーや一時JSONは作らない。

## 4. 回転の計算と適用

BoneMapperでHumanoidを検証しHumanBodyBonesから肩・上腕・前腕・腰・大腿・下腿・足・首を取得。PoseRetargeterは実測した世界座標の軸で左右と奥行きを合わせ、正規化した方向と基準姿勢の差をQuaternionで求め、親から順にローカル回転へ変換する。低信頼度、ゼロ長、任意ボーン欠落はスキップする。詳細は [PoseRetargeting.md](PoseRetargeting.md)。

PoseApplierはPrefab編集モードと永続アセットを拒否。対象ごとに初回適用前の回転を保持し、Undoを一操作にまとめる。異なる体格で反復適用、Undo、リセット後の回転、位置・スケール・骨長の不変性、FBXとPrefabに差分がないことを確認する。
