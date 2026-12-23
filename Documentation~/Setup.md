# Issue #6 開発環境の検証

## 実測結果

[Windows Server 2022 の実行ログ](https://github.com/H-ampk/unity-photo-to-pose/actions/runs/50950969973/job/157289963298)。CPython 3.11.9 AMD64、MediaPipe Tasks 0.10.21、Pillow 11.3.0。venvでpip check成功。通常時と、venvおよびベースPythonにWindows Firewallの送信ブロック規則を設定した再実行で、JPEG・PNGとも各33点を取得。通信遮断の有効性の独立確認、端末全体の切断、個人PCでの実行は未検証。

- Pose Landmarker Full float16 v1（[ライセンスの確認状況](../THIRD_PARTY_NOTICES.md)） SHA-256 `5134A3AAD27A58B93DA0088D431F366DA362B44E3CCFBE3462B3827A839011B1`
- pose.jpg SHA-256 `C8A830ED683C0276D713DD5AEDA28F415F10CD6291972084A40D0D8B934ED62B`

下記の直接依存から解決した一覧を Python~/requirements.txt に保存した。固定一覧からの再構築は未検証。Unityはローカル実行基盤の起動エラー（setup refresh had errors）により未検証。最低対応版は未確定。

## Windowsでの再現手順

作業ツリーがクリーンなことを git status で確認する。変更があれば別クローンを使用する。PRのブランチを取得し、リポジトリのルートでPowerShellを開く。以下は毎回新しい一時ディレクトリで実行する。ダウンロード段階では通信が必要。

```powershell
$requirements = (Resolve-Path 'Python~/requirements.txt').Path
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
New-Item -ItemType Directory -Path $work
Set-Location $work
py -3.11-64 -m venv env
./env/Scripts/python -m pip install --only-binary=:all: -r $requirements
./env/Scripts/python -m pip check
./env/Scripts/python -m pip freeze
Invoke-WebRequest 'https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task' -OutFile pose_landmarker_full.task
Invoke-WebRequest 'https://storage.googleapis.com/mediapipe-assets/pose.jpg' -OutFile pose.jpg
Get-FileHash pose* -Algorithm SHA256
```

下記を作業ディレクトリの check.py に保存する。公開サンプルのJPEGをPNGにも変換し、同一人物で両形式を確認する。

```python
import sys
import struct
from pathlib import Path

import mediapipe as mp
from PIL import Image

if sys.version_info[:2] != (3, 11) or struct.calcsize("P") != 8:
    raise RuntimeError("Expected Python 3.11 x64")
print(sys.version, mp.__version__)
with Image.open("pose.jpg") as source:
    if source.format != "JPEG":
        raise ValueError("Expected JPEG")
    source.save("pose.png")

options = mp.tasks.vision.PoseLandmarkerOptions(
    base_options=mp.tasks.BaseOptions(
        model_asset_buffer=Path("pose_landmarker_full.task").read_bytes(),
        delegate=mp.tasks.BaseOptions.Delegate.CPU,
    )
)
with mp.tasks.vision.PoseLandmarker.create_from_options(options) as detector:
    for path in ("pose.jpg", "pose.png"):
        result = detector.detect(mp.Image.create_from_file(path))
        for poses in (result.pose_landmarks, result.pose_world_landmarks):
            if len(poses) != 1 or len(poses[0]) != 33:
                raise RuntimeError(f"Expected one pose with 33 landmarks in {path}")
        print(path, "CPU 33 image + 33 world")
```

モデルのハッシュを照合してから `./env/Scripts/python check.py` を実行する。次にネットワークを切断した検証用PCで同じコマンドを再実行する。いずれも終了値0、両形式で画像座標33点・世界座標33点を期待する。終了後は一時ディレクトリを確認して削除する。

## Unity 2022.3.22f1 の手動確認

1. Unity Hubで空の3Dプロジェクトをリポジトリ外に作る。Package ManagerでUnity Test Frameworkを導入し、解決版を記録する。
2. Add package from disk から本パッケージの package.json を選び、Unity Photo to Pose が表示されることを確認する。
3. 検証プロジェクトの Packages/manifest.json のトップレベルに `"testables": ["com.h-ampk.photo-to-pose"]` を追加する。既存配列があれば要素を追記する。
4. Consoleにコンパイルエラーがなく、Library/ScriptAssemblies に PhotoToPose.Editor.dll が生成されることを確認する。Window > General > Test Runner の EditMode で EditorAssemblyContainsPoseEstimator を検出し実行する。
5. Editorを終了して同じプロジェクトを再度開き、導入状態、Console、テスト検出と実行結果を再確認する。Editor.logとテスト結果を記録する。メニューや姿勢推定の動作は対象外。

## 姿勢推定CLI

上記の検証用ディレクトリでモデルとサンプルのハッシュを確認し、リポジトリのルートに戻る。以下では検証用ディレクトリを $work とする。

```powershell
$env:POSE_MODEL = Join-Path $work 'pose_landmarker_full.task'
$env:POSE_IMAGE = Join-Path $work 'pose.jpg'
$python = Join-Path $work 'env/Scripts/python.exe'
& $python Python~/estimate_pose.py --image $env:POSE_IMAGE --model $env:POSE_MODEL
& $python -m unittest discover -s Python~/tests -v
```

既定は v1。上記の推論コマンドの末尾に `--schema-version 2` を付けると画像座標も取得できる。Unity 側のプロセス起動は schema v2 を明示指定する。通常 UI の推論ボタンは #14 まで未接続。

CLI は引数で指定したローカルの単一人物の PNG/JPEG を EXIF 補正し、CPU で処理する。モデルの自動取得は行わない。標準出力は [PoseSchema v1 / v2](PoseSchema.md) の JSON 1件で、成功は終了値0、失敗は非ゼロ。標準出力や画像パスはログに保存しない。

テスト用環境変数のいずれかがない場合、実推論テストはスキップされる。単体テストだけを実行する場合は discover に `-p test_unit.py` を追加する。オフライン検証ではセットアップ後にネットワークを切断して再実行する。

引数の省略・値なし・空文字は、--image なら INVALID_IMAGE、--model なら MODEL_ERROR を返す。両方に不備がある場合は --image を優先する。未知の引数は推論前に拒否する。v1 に引数専用のエラーコードがないため、未知の引数には従来どおり INVALID_IMAGE を返す。
