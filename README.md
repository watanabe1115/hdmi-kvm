# HDMI KVM

HDMI キャプチャボードと CH9329（シリアル → USB キーボード/マウス変換）を使って、
別の PC の画面を手元の Windows に映し、そのまま操作する KVM アプリです。

```
[手元の PC] ──USB── キャプチャボード ──HDMI── [相手の PC]
            └─USB── CH9329 (MR-CH9329EMU-USB) ──USB── ┘
```

- 相手 PC の画面をウィンドウに表示（1920x1080 / 最大 60fps）
- 映像の上でのマウス操作がそのまま相手 PC のマウスになる（絶対座標なのでずれない）
- ウィンドウが前面の間はキーボードを丸ごと横取りして送る（Win キー、Alt+Tab、Shift+矢印なども届く）
- 相手 PC にドライバのインストールは不要（普通の USB キーボード/マウスとして認識される）

## 必要なもの

| 物 | 確認済みの構成 |
|---|---|
| CH9329 モジュール | みんなのラボ MR-CH9329EMU-USB（CH340 + CH9329、COM ポートは自動検出） |
| キャプチャボード | MS2130 系 UVC キャプチャ（`USB3.0 capture`, VID 345F） |
| 手元の PC | Windows 10 2004 以降 / Windows 11（x64・ARM64） |
| .NET | [.NET Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) 10 以降（PC の CPU に合わせて x64 / Arm64 版） |

CH340 のドライバが入っていない場合は WCH 公式の `CH341SER.EXE` を入れてください（ARM64 対応）。

.NET Desktop Runtime は winget でも入れられます。

```bash
winget install Microsoft.DotNet.DesktopRuntime.10
```

## 使い方

1. `HdmiKvm.exe` をダブルクリックして起動します。
2. 右上に `COM3 接続中 / 映像: 1920x1080 60fps` のように表示されれば準備完了です。
3. 映像の上でマウスを動かす・クリック・ホイール → 相手 PC に送られます。
4. ウィンドウが前面にある間に押したキー → 相手 PC に送られます（`キー取り込み中` と表示）。
   - 手元の操作に戻るには、ほかのウィンドウをマウスでクリックします。
   - 上部の「キーを取り込む」を外すとキーは送られません。
5. 上部のボタン
   - **Ctrl+Alt+Del** … OS の仕様でキーボードからは横取りできないため、ボタンで送ります。
   - **全キー解放** … キーやマウスボタンが押しっぱなしになったときに使います。

キーは物理的な位置（スキャンコード）で送るため、**手元と相手のキーボード配列（JIS / US）をそろえて**ください。
JIS 固有のキー（半角/全角、変換、無変換、カタカナひらがな、¥、ろ）にも対応しています。

## ビルド

.NET 10 SDK が必要です。

```bash
dotnet build
```

配布用の 1 ファイル exe（.NET ランタイムは同梱しない。約 25MB）:

```bash
dotnet publish src/HdmiKvm -c Release -r win-arm64 -o artifacts/win-arm64
```

x64 の PC 向けは `-r win-x64` にします。

## 構成

ソースは `src/HdmiKvm/` にあります。

| ファイル | 役割 |
|---|---|
| `Device/Ch9329.cs` | CH9329 のシリアルプロトコル（フレーム組み立て、チェックサム、応答の読み取りと再送） |
| `Device/CommandQueue.cs` | 送信を 1 スレッドに集約。マウス移動は最新位置だけ送る |
| `Input/KeyboardHook.cs` | 低レベルキーボードフック（前面の間だけ横取り） |
| `Input/KeyMap.cs` | スキャンコード → USB HID usage の対応表 |
| `Video/CaptureSource.cs` | Windows MediaCapture でキャプチャボードの映像を取り込む |
| `MainWindow.xaml(.cs)` | 映像表示とマウス・キー入力の処理 |

## 実装メモ

- CH9329 の既定は 9600bps / 8N1。1 コマンド（送信 + 応答待ち）は約 34ms で、マウス移動は毎秒約 30 回送れる。
- コマンドを連続で送ると、まれに途中で切れた応答フレームが混ざる。チェックサムが合う期待コマンドの応答まで読み進め、
  キーボードと絶対座標マウスは状態の送信なので失敗したら送り直している（相対移動とホイールは二重になるので送り直さない）。
- Windows on ARM（Snapdragon）では OpenCV の MSMF / DirectShow でこのキャプチャボードの取り込みを開始できなかった
  （`0xC00D3704`）。カメラアプリと同じ MediaCapture API なら取り込めるので、そちらを使っている。
- NV12 → BGRA の変換は `MediaFrameReader` に任せている（自前で変換するより大幅に速い）。
- キャプチャボードは排他モードで開くので、このアプリの起動中はカメラアプリなどで同時に映せない。
