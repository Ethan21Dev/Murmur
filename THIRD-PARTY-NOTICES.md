# Third-party notices

Murmur's installer includes the components below. Each is used under its own license.

| Component | Used for | License |
| --- | --- | --- |
| [.NET runtime, WPF and Windows Forms](https://github.com/dotnet) | The app runtime (Murmur is published self-contained) | MIT, © .NET Foundation and Contributors |
| [NAudio](https://github.com/naudio/NAudio) (NAudio.Core and NAudio.Wasapi 3.3.0) | Recording from the microphone | MIT, © Mark Heath |
| [C#/WinRT](https://github.com/microsoft/CsWinRT) (WinRT.Runtime.dll) | Calling Windows APIs (start at sign-in) | MIT, © Microsoft Corporation |
| Windows SDK projection (Microsoft.Windows.SDK.NET.dll) | Calling Windows APIs (start at sign-in) | [Microsoft Windows SDK license](https://aka.ms/WinSDKLicenseURL), © Microsoft Corporation |

The installer is built with [Inno Setup](https://jrsoftware.org/isinfo.php), © Jordan Russell and Martijn Laan, which allows the installers it makes to be shared freely.

## Not included

Murmur doesn't include these. You install or download them yourself, under their own terms:

- **GenieX** (Qualcomm), the runtime that runs the speech model on the NPU.
- **Gemma 4 E2B** (Google), the speech model. GenieX downloads it from its source, and it's covered by Google's Gemma terms of use.

## MIT License (applies to .NET, NAudio and C#/WinRT above)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
