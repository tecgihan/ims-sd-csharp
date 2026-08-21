# IMS-SD C# ライブラリ

IMS-SDデバイス用の.NET 8 / Windowsライブラリです。シリアル通信によるデバイス制御、リアルタイムデータ収集、SDカード操作、BINファイル変換を提供します。Python参照実装 [tecgihan/ims-sd-python](https://github.com/tecgihan/ims-sd-python) の通信手順とデータ形式をC#で実装しています。

## 機能

- **デバイス接続・制御**: 接続、状態取得、設定変更、外部トリガ、停止
- **リアルタイムデータ収集**: PCへの9軸データ取得とUTF-8 CSV保存
- **SDカード操作**: ファイル一覧、ダウンロード、削除
- **BINファイル変換**: SDから取得したformat v2 BINのCSV変換
- **校正データ対応**: 加速度・ジャイロ・地磁気の校正値を用いた工学値変換
- **安全な復帰**: 記録、外部トリガ待受、タイムアウト、例外時にSTOPとIDLE復帰を試行

## プロジェクト構成

### 核心モジュール

- `src/TecGihan.ImsSd/ImsDevice.cs` - デバイス接続、設定、状態、SD操作
- `src/TecGihan.ImsSd/Protocol.cs` - シリアル通信、モデル、パケット解析
- `src/TecGihan.ImsSd/Recording.cs` - PC/SD記録と外部トリガ待受
- `src/TecGihan.ImsSd/BinToCsvConverter.cs` - BIN→CSV変換

### 確認・試験

- `tools/ImsSd.DeviceProbe/` - 実機確認コンソール
- `tests/TecGihan.ImsSd.Tests/` - 実機を必要としないFake通信テスト

## 必要環境

- Windows
- .NET 8 SDK
- IMS-SD、firmware 2.2.0以上
- シリアルポート（921600 bps、8N1、RTS/CTS）

接続時に対象機種であることを確認します。

## ビルドとテスト

```powershell
dotnet test IMS-SD.sln -c Release
```

## 基本的な使用方法

### 1. デバイス接続と測定条件設定

```csharp
using TecGihan.ImsSd;

await using var device = new ImsDevice(new SerialPortTransport());
await device.ConnectAsync("COM3");

await device.SetFrequencyAsync(100);
await device.SetMatomePcAsync(10);
await device.SetAccelerationRangeAsync(AccelerationRange.PlusMinus30G);
await device.RefreshCalibrationAsync();
```

設定変更はIDLE状態でのみ可能です。IDLE以外では `ImsProtocolException` が発生します。

### 2. PCデータ記録

```csharp
var recorder = new ImsRecorder(device);
await recorder.RecordPcWithoutSdSavingAsync(
    "record.csv",
    TimeSpan.FromSeconds(10));
```

`RecordPcWithoutSdSavingAsync` は、SD保存が有効な場合に一時的に無効化してからPC記録し、終了時に元の設定へ復元します。外部トリガ待受を使う場合は `RecordPcWithExternalTriggerWithoutSdSavingAsync` を使用します。

### 3. SDファイル操作

```csharp
var files = await device.ListFilesAsync();
foreach (var file in files)
    Console.WriteLine($"{file.FileName}: {file.Size} bytes");

await using var output = File.Create("TESTA001.BIN");
await device.DownloadFileAsync("TESTA001.BIN", output);
```

`DeleteFileAsync` は不可逆です。対象名を一覧で確認し、明示承認を得た場合だけ呼び出してください。

### 4. BINファイル変換

```csharp
await BinToCsvConverter.ConvertAsync("TESTA001.BIN", "TESTA001.csv");
```

## 主要API

| 分類 | C# API |
|---|---|
| 接続・状態 | `ConnectAsync`、`DisconnectAsync`、`RefreshAsync`、`GetStatusAsync` |
| 設定・校正 | `GetSettingsAsync`、`RefreshCalibrationAsync`、`SetFrequencyAsync`、`SetAccelerationRangeAsync`、`SetGyroRangeAsync`、`SetMatomePcAsync` |
| 詳細設定 | `SetAccelerometerBandwidthAsync`、`SetGyroscopeBandwidthAsync`、`SetSaveToFlashAsync`、`SetHeaderAsync`、`SetStepNumberAsync`、`SetSaveTimeAsync`、`SetSaveIntervalAsync`、`SetLowBatteryStopAsync`、`SetLowBatteryThresholdAsync` |
| 測定制御 | `EnterExternalTriggerAsync`、`SendTriggerAsync`、`StopMeasurementAsync` |
| PC/SD記録 | `ImsRecorder` の `RecordPc*`、`RecordSd*` メソッド |
| SD操作 | `GetFileCountAsync`、`GetFileInfoAsync`、`ListFilesAsync`、`DownloadFileAsync`、`DeleteFileAsync` |
| データ変換 | `ReadRealtimeAsync`、`PacketParser.Parse`、`BinToCsvConverter.ConvertAsync` |

## データ形式

### PCリアルタイムデータ

- ヘッダー: `0xAA` × 4
- 温度: `int16 little-endian`
- SOC: `uint16 little-endian`
- 9軸データ: `9ch × int16 little-endian × PCまとめ数`
- フッター: `0x55` × 4
- パケットサイズ: `12 + 18 × PCまとめ数` bytes

デバイス内の各9軸データ順はZ, X, Yです。C# APIでは加速度・ジャイロのY/Z符号を反転し、加速度はG、ジャイロはdeg/s、地磁気はµT、温度は℃に変換します。

### SDファイルダウンロード

- 8194 bytes単位で受信
- 先頭2 bytes: データ長（little-endian）
- `0xFFFF`: ダウンロード失敗
- `0x0000`: ダウンロード完了

firmware 2.2.0でダウンロード終了応答が`LOAD_STOP_OK`であることを確認済みです。参照実装由来の`SET_START_LOAD_OK`も後方互換として受け入れます。

## 測定可能範囲

- **測定周波数**: 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000 Hz
- **加速度レンジ**: ±4, ±8, ±16, ±30 G
- **ジャイロレンジ**: ±4000 deg/s
- **加速度帯域コード**: 0（50 Hz）、1（110 Hz）、2（250 Hz）、3（500 Hz）
- **ジャイロ帯域コード**: 0（50 Hz）、1（120 Hz）、2（200 Hz）、3（400 Hz）
- **PCまとめ数**: 1, 2, 5, 10, 20, 50, 100

## 実機確認ツール

ポート列挙、情報取得、設定確認、校正値取得、PC/SD記録、SD一覧・ダウンロード・削除、BIN変換を実行できます。

```powershell
dotnet run --project tools/ImsSd.DeviceProbe -- ports
dotnet run --project tools/ImsSd.DeviceProbe -- info COM3
dotnet run --project tools/ImsSd.DeviceProbe -- settings COM3
dotnet run --project tools/ImsSd.DeviceProbe -- record-pc COM3 record.csv 10
dotnet run --project tools/ImsSd.DeviceProbe -- files COM3
```

`record-*`、`delete`、`stop` は実機を操作します。必ず接続先・配線・無荷重・外部トリガ状態・SD内データを確認し、時間上限と明示した対象名を指定してください。

## 検証状況

COM3 / firmware 2.2.0で、接続・再接続、全周波数、全加速度レンジ、PCまとめ数、帯域設定、通常／外部トリガのPC・SD記録、外部トリガ未入力時の停止復帰、SD一覧・ダウンロード・削除、BIN→CSV変換を確認しました。

自動テストはFake通信で、パケット不正、分割受信・連結受信、通信断・タイムアウト、STOP書込み失敗、SDダウンロード失敗、外部トリガ未入力時の停止復帰を検証します。

## 注意事項

- 設定変更はIDLE状態でのみ可能です。
- 通信断、タイムアウト、不正パケット、SDダウンロード失敗は例外として通知されます。
- STOPまたは切断時は、停止完了とIDLE復帰を確認してからポートを閉じます。
- SD削除は復元できません。
- 実機操作は機器・周辺設備の安全を確認した上で実施してください。
