# Unity Photo to Pose

## 日本語

VRChatの撮影や改変に向け、参考写真から既存のHumanoidアバターにポーズを付ける無料のUnity Editor拡張を開発しています。WindowsのCPUで処理し、写真を外部に送信せず、有料APIも使わない設計です。回転計算の座標と左右は [PoseRetargeting.md](Documentation~/PoseRetargeting.md)、適用とリセットは [PoseApplication.md](Documentation~/PoseApplication.md) を参照してください。

[Python CLI](Documentation~/Setup.md) でPNG/JPEGから33点を推定できます。Unity の **Tools > Photo to Pose** で画像を選び、Python とモデルのパスを設定して **Estimate Pose** を押すと、CPU で schema v2 の推論を行い骨格を重ねて表示します。アバターがなくても推定とプレビューは使えます。シーン内の Humanoid を選んで **Apply** すると姿勢を書き込み、**Reset** で初回適用前の姿勢へ戻せます。Undo / Redo に対応しています。モデルやPython環境は付属しません。

開発用に構成を確認するには、リポジトリを取得し、別の検証用Unityプロジェクトで Package Manager の「Add package from disk」からルートの package.json を選びます。Unity 2022.3.22f1 で検証しています。プレビューは 32 MiB、16,777,216 画素、各辺 8192 px（GPU の上限が低い場合はその値）までです。プレビューは JPEG の APP1 と PNG の eXIf から EXIF Orientation（1〜8）を読み、元画像を変更せずに向きを補正します。情報がない場合や解析できない場合は元の向きを使用します。

**Show Skeleton** は推定に成功すると、補正後の画像へ正規化座標33点の関節と接続線を重ねて表示します。推論は [--schema-version 2](Documentation~/PoseSchema.md) を使い、画像座標と世界座標の両方を取得します。処理中は進捗を表示し、**Cancel** で止められます。環境確認中も Cancel できます。失敗時は古い骨格を消し、次に行う操作が分かるメッセージを出します。胴体の信頼度不足と、腕など一部の信頼度不足は区別して表示します。

## English

A free, open-source Unity Editor extension that converts reference images into humanoid avatar poses using local AI.

The [Python CLI](Documentation~/Setup.md) estimates 33 landmarks locally on Windows CPUs. Open **Tools > Photo to Pose**, choose a photo, set the Python and model paths, then press **Estimate Pose** to run schema v2 inference on CPU and preview the skeleton. Estimation works without an avatar. Select a scene Humanoid and press **Apply** to write the pose, or **Reset** to restore the pose from immediately before the first Apply. Undo and Redo are supported. No Python environment or model is included. See [PoseRetargeting.md](Documentation~/PoseRetargeting.md) for landmark axes and local rotation, and [PoseApplication.md](Documentation~/PoseApplication.md) for Apply, Undo and Reset.

The preview applies EXIF orientations 1–8 to JPEG and PNG images without modifying the file. **Show Skeleton** renders 33 normalized image landmarks after a successful estimate. Estimation uses `--schema-version 2` for both image and world landmarks. Cancel stops an in-flight run. Failures clear the previous overlay and show the next action. World coordinates are never used for the overlay.

To inspect the package, clone this repository and select its package.json via Package Manager → Add package from disk in a separate test project. Installation and supported versions await validation.

## Roadmap / 開発予定

| Version | Scope / 範囲 |
| --- | --- |
| [0.1.0](https://github.com/H-ampk/unity-photo-to-pose/issues/1) | Local pose estimation, Undo and reset / 基本機能 |
| [0.2.0](https://github.com/H-ampk/unity-photo-to-pose/issues/2) | Pose correction / 姿勢補正 |
| [0.3.0](https://github.com/H-ampk/unity-photo-to-pose/issues/3) | Hands and fingers / 手指 |
| [0.4.0](https://github.com/H-ampk/unity-photo-to-pose/issues/4) | Clips and presets / 保存 |
| [1.0.0](https://github.com/H-ampk/unity-photo-to-pose/issues/5) | Bilingual UI and distribution / 日英UIと配布 |

[MVP plan / 実装計画](Documentation~/MVP.md) · [MIT](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

Keep main stable. Use feature branches, Conventional Commits and reviewed PRs. Merge only after explicit approval. Report untested cases separately.
