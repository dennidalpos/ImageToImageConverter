# Third-party credits

ImageToImageConverter's own code is released under the [MIT License](LICENSE). The components below are redistributed with the published executable under their own licenses.

| Component | Use | License |
|---|---|---|
| [Magick.NET](https://github.com/dlemstra/Magick.NET) (`Magick.NET-Q16-x64`, `Magick.NET.Core`) | Image decoding and encoding | Apache License 2.0 |
| [ImageMagick](https://imagemagick.org) and its bundled delegate libraries (libheif, libde265, libaom/dav1d, libwebp, libjxl, libjpeg-turbo, libpng, libtiff, OpenJPEG, LibRaw, librsvg, lcms2, zlib and others), shipped inside Magick.NET's native library | Codecs | ImageMagick License; each delegate keeps its own license (see `Notice.txt` in the [Magick.NET-Q16-x64 NuGet package](https://www.nuget.org/packages/Magick.NET-Q16-x64)) |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM helpers | MIT |
| [.NET runtime and WPF](https://github.com/dotnet) | Self-contained runtime included in the single-file build | MIT |

Test-only dependencies (xUnit, Microsoft.NET.Test.Sdk, coverlet) are not redistributed.

If you redistribute the published executable, include this file and the license texts of the components above.
