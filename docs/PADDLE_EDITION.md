# PDF Workset v6.2.1 — 内蔵OCR

v6.2.1のMac・Windows配布版は、PaddleOCRを内蔵した検索可能PDFの生成に対応します。

## 使い方

アプリ名は「PDF Workset v6.2.1」です。「OCR処理」でPDFを追加し、「PDFの言語」、認識対象ページ、PDF保存先を選び、「開始」を押します。検索可能なPDFを保存します。

- 日本語（横書き）: 日本語用PP-OCRv4認識モデル、横書きの読み順。
- 日本語（縦書き）: 日本語用PP-OCRv4認識モデル、右の列から読む順序と縦方向の文字レイヤー。
- 英語: 英語用PP-OCRv4認識モデル。
- 日本語・英語 混在: PP-OCRv6 small多言語認識モデル。

検出は全項目でPP-OCRv6 smallを使用します。専用の辞書もモデルとともに埋め込み、認識中のダウンロードや外部送信はありません。混在は横書き向けです。

[検索可能PDFの仕様・検証・制限](SEARCHABLE_PDF.md)を参照してください。

Mac版はApple Silicon用、ad-hoc署名で未公証です。Tesseract・Python・GPUは不要です。Windows x64版は.NET・認識モデル・Visual C++の必要なDLLをexeに内蔵します。v6.2.1の配布前検証はWindows Server 2022/2025で同じexeの通信遮断下の主要機能・実ウィンドウ検証を実行します。Windows 10/11の実機、Visual C++未導入VM、PC全体の通信切断、OSのファイル選択ダイアログと全マウス操作の網羅は未確認です。結果JSONはリリースに添付します。

## モデルの確認

モデルと辞書のハッシュはソースの `src/PDFWorkset/ocr/paddle/manifest.json` に記録しています。
