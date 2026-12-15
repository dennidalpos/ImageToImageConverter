# Third-party credits

ImageToImageConverter's own code is released under the [MIT License](LICENSE). The components below are redistributed with the published executable under their own licenses.

| Component | Use | License |
|---|---|---|
| [Magick.NET](https://github.com/dlemstra/Magick.NET) (`Magick.NET-Q16-x64`, `Magick.NET.Core`) | Image decoding and encoding | Apache License 2.0 |
| [ImageMagick](https://imagemagick.org) and its bundled delegate libraries (libheif, libde265, libaom/dav1d, libwebp, libjxl, libjpeg-turbo, libpng, libtiff, OpenJPEG, LibRaw, librsvg, lcms2, zlib and others), shipped inside Magick.NET's native library | Codecs | ImageMagick License; each delegate keeps its own license (see `Notice.txt` in the [Magick.NET-Q16-x64 NuGet package](https://www.nuget.org/packages/Magick.NET-Q16-x64)) |
| [libheif](https://github.com/strukturag/libheif) 1.23.7, as `heif.dll` inside the executable | HEIC output | GNU LGPL 3.0 (`LICENSE-libheif.txt` in the zip) |
| [kvazaar](https://github.com/ultravideo/kvazaar) 2.3.2, linked into `heif.dll` | HEVC encoder for HEIC output | BSD 3-Clause (`LICENSE-kvazaar.txt` in the zip) |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM helpers | MIT |
| [.NET runtime and WPF](https://github.com/dotnet) | Self-contained runtime included in the single-file build | MIT |

`heif.dll` is built from unmodified sources with `tools/build-libheif.ps1` (vcpkg, pinned commit in the script). To use your own build of libheif, put a compatible `heif.dll` next to `ImageToImageConverter.exe`: the app loads it instead of the bundled one.

Test-only dependencies (xUnit v3 and Microsoft.Testing.Platform) are not redistributed.

If you redistribute the published executable, include this file and the license texts of the components above.
