# Third-party notices

StripWolf Server ships native and managed components made by others. This file lists those whose licenses ask for a notice in
binary distributions (the Docker image copies it to `/app/THIRD-PARTY-NOTICES.md`). The licenses of the other NuGet packages are
in the packages themselves (see `Directory.Packages.props`); ImageSharp is used under the Six Labors Split License (`sixlabors.lic`).

## PDFium

PDF pages are read and rendered with [PDFium](https://pdfium.googlesource.com/pdfium/), loaded as the native library
`libpdfium.so` (Linux), `pdfium.dll` (Windows) or `libpdfium.dylib` (macOS) next to the server binary. The binaries come from the
NuGet packages `bblanchon.PDFium.Linux`, `bblanchon.PDFium.Win32` and `bblanchon.PDFium.macOS` of
[pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) 161.0.8206 (Chromium branch 8206; the build scripts and
packages are licensed under the Apache License 2.0, https://www.apache.org/licenses/LICENSE-2.0).

```
Copyright 2014 The PDFium Authors

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

PDFium's original code is copyright 2014 Foxit Software Inc. The library statically includes third-party code under these
licenses (which of them depends on the build options; libtiff only comes with XFA builds) (the full texts are in PDFium's source tree, `third_party/*/LICENSE` of the branch above):

| Component | License |
|---|---|
| FreeType | FreeType License (FTL) |
| libjpeg-turbo | IJG License, BSD-3-Clause, zlib License |
| libpng | libpng License (PNG Reference Library License v2) |
| zlib | zlib License |
| OpenJPEG | BSD-2-Clause |
| Little CMS (lcms2) | MIT |
| Anti-Grain Geometry 2.3 | AGG License (BSD-style) |
| libtiff | libtiff License (BSD-style) |
| Abseil | Apache License 2.0 |

## ZXing.Net

The back-cover barcodes (library option "ISBN from the barcode on the back cover") are decoded with the 1D barcode readers of
[ZXing.Net](https://github.com/micjahn/ZXing.Net) 0.16.11 (NuGet package `ZXing.Net`, compiled into the server binary), a port of
[ZXing](https://github.com/zxing/zxing) ("Zebra Crossing"). Only its managed core is used, unmodified; the server supplies the
pixels through its own `LuminanceSource`.

```
Copyright ZXing authors (ZXing); Michael Jahn (ZXing.Net port)

Licensed under the Apache License, Version 2.0 (the "License");
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

    https://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
```

## ONNX Runtime, RapidOCR and the PP-OCR models (text recognition)

The ISBN search on imprint pages (`docs/ocr.md`) runs two neural networks with [ONNX Runtime](https://github.com/microsoft/onnxruntime)
1.32 (NuGet package `Microsoft.ML.OnnxRuntime`), loaded as the native library `libonnxruntime.so` (Linux), `onnxruntime.dll`
(Windows) or `libonnxruntime.dylib` (macOS) next to the server binary. The notices of the libraries built into it are in
`ocr/onnxruntime-ThirdPartyNotices.txt`.

```
MIT License

Copyright (c) Microsoft Corporation

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

The models in the folder `ocr` next to the binary, `PP-OCRv6_det_small_int8.onnx` and `PP-OCRv6_rec_tiny.onnx`, are the PP-OCRv6
models of [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) (weights copyright Baidu and/or the PaddleOCR rights holders) as
[RapidOCR](https://github.com/RapidAI/RapidOCR) converts them to ONNX, published by [Greenshot](https://github.com/greenshot/greenshot)
(release `rapidocr-models-1`): the recognition model unchanged, the detection model converted to ONNX opset 13 and quantized to
8 bit by the Greenshot developers. They are licensed under the Apache License, Version 2.0 (`ocr/RapidOCR-LICENSE.txt`, with
RapidOCR's model attribution in `ocr/RapidOCR-MODEL_LICENSES.md`).

The text detection and recognition steps (`src/StripWolf.Server.Ocr/PageTextReader.cs`, `src/StripWolf.Server.Application/Ocr/TextLineFinder.cs`) are ported from
RapidOCR 3.10 (Copyright (c) 2021 RapidOCR Authors, Apache License, Version 2.0) by way of Greenshot's C# port (GPL-3.0) and
changed for this server (greyscale pages, upright lines, no word boxes); the files say so in their headers.

RapidOCR, PaddleOCR and ONNX Runtime are names of their owners, named here only to say where these parts come from; their owners
do not endorse this server.

## Test fixtures (not shipped)

The test archives in `tests/StripWolf.Server.Tests/Core/Fixtures` are not part of the image; their origins are listed in that
folder's `README.md`. `rar4_solid.rar` is `Rar.solid.rar` from the test archives of
[SharpCompress](https://github.com/adamhathcock/sharpcompress):

```
The MIT License (MIT)

Copyright (c) 2014  Adam Hathcock

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```
