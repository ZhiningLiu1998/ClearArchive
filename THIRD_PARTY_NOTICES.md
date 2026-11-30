# Third-party notices

ClearArchive is licensed under GPL-3.0-or-later; see `LICENSE`.

The Windows package includes the following third-party components, unmodified, under their own
licenses. The license texts are in the `licenses` folder of this repository and of the package.

| Component | Version | License | License text |
| --- | --- | --- | --- |
| [.NET runtime](https://github.com/dotnet/runtime) (Microsoft.NETCore.App.Runtime.win-x64) | 10.0; exact version in `ClearArchive.deps.json` | MIT, with the third-party notices it lists | `licenses/dotnet-runtime/LICENSE.TXT`, `licenses/dotnet-runtime/THIRD-PARTY-NOTICES.TXT` (package only) |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia): Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Skia, Avalonia.Win32, Avalonia.X11, Avalonia.FreeDesktop, Avalonia.Native, Avalonia.Remote.Protocol | 11.3.23 | MIT | `licenses/Avalonia.txt` |
| [Avalonia.Angle.Windows.Natives](https://www.nuget.org/packages/Avalonia.Angle.Windows.Natives/2.1.25547.20250602) (ANGLE, `av_libglesv2.dll`) | 2.1.25547.20250602 | BSD-3-Clause | `licenses/ANGLE.txt` |
| [SkiaSharp](https://github.com/mono/SkiaSharp) and SkiaSharp.NativeAssets.Win32 (`libSkiaSharp.dll`) | 2.88.9 | MIT; the native library includes Skia and other components | `licenses/SkiaSharp.txt`, `licenses/SkiaSharp-ThirdParty.txt` |
| [HarfBuzzSharp](https://github.com/mono/SkiaSharp) and HarfBuzzSharp.NativeAssets.Win32 (`libHarfBuzzSharp.dll`) | 8.3.1.1 | MIT; the native library includes HarfBuzz | `licenses/HarfBuzzSharp.txt`, `licenses/HarfBuzzSharp-ThirdParty.txt` |
| [MicroCom.Runtime](https://github.com/kekekeks/MicroCom) | 0.11.0 | MIT | `licenses/MicroCom.txt` |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) | 0.21.3 | MIT | `licenses/Tmds.DBus.txt` |
| [SharpCompress](https://github.com/adamhathcock/sharpcompress) | 1.0.0 | MIT | `licenses/SharpCompress.txt` |

Build and test tools, such as xUnit and Avalonia.Headless.XUnit, are not included in the package.

The repository's RAR test archives (`tests/ClearArchive.Core.Tests/Fixtures/rar*.rar`) come from
[libarchive](https://github.com/libarchive/libarchive). Their sources and terms are in
`tests/ClearArchive.Core.Tests/Fixtures/libarchive-sources.json` and
`tests/ClearArchive.Core.Tests/Fixtures/LICENSE.libarchive.txt`. They are not part of the package.
