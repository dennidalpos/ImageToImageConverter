<h1 align="center">ImageToImageConverter</h1>

<p align="center">
  <strong>Convert any image to any format, one file or thousands at a time.</strong><br />
  HEIC, RAW, AVIF, WebP, JPEG XL, PNG, TIFF and more. Everything runs on your PC, and the codecs are built in.
</p>

<p align="center">
  <img alt="Windows 10/11 x64" src="https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D4?logo=windows&logoColor=white" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" />
  <img alt="WPF Fluent" src="https://img.shields.io/badge/UI-WPF%20Fluent-6C3FC5" />
  <img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-green" />
</p>

<p align="center">
  <a href="https://github.com/dennidalpos/ImageToImageConverter/releases/latest/download/ImageToImageConverter.exe"><strong>⬇ Download for Windows</strong></a>
  ·
  <a href="https://github.com/dennidalpos/ImageToImageConverter/releases/latest">Release notes</a>
</p>

<p align="center">
  <img src="docs/images/analysis.jpg" alt="ImageToImageConverter analysing a folder of mixed images before conversion" width="900" />
</p>

---

## Why

iPhone photos come out as HEIC, cameras shoot RAW, the web wants WebP or AVIF, and older programs only open JPEG. ImageToImageConverter handles all of these in one window. Drop a folder in, check what was found, choose the output and convert.

- **No extra installs.** HEIC, AVIF, WebP and RAW support ships inside the app, HEIC output included, so you don't need extensions from the Microsoft Store.
- **Safe by default.** Originals are never overwritten. A failed file never leaves a half-written output behind. Deleting the originals is opt-in, happens only after a successful conversion, and always asks first.
- **Checks files first.** Every file is analysed before conversion. Corrupted files, empty files and files with the wrong extension (say, a `.heic` that is really a JPEG) are flagged up front instead of failing halfway through.

## Features

| | |
|---|---|
| **Single files or batches** | Add files or whole folders (subfolders optional) with the buttons, by drag and drop, or by passing paths on the command line. |
| **Detects the real format** | Reads the file signature instead of trusting the extension. Shows resolution, capture date, camera model and whether the file has GPS data. *Deep check* fully decodes every file. |
| **Clear status list** | Each file is marked *To convert*, *Wrong extension*, *Already converted*, *Same format* or *Unreadable*, with its planned output name and the conversion result. Includes search, filters and quick selection. |
| **Live preview** | Shows a thumbnail of the selected file with its details. |
| **Output options** | Adjustable quality, plus lossless mode for WebP, AVIF and JPEG XL. Transparency is flattened onto white when the target format has no alpha channel. Animated GIF and WebP stay animated. |
| **Resize** | Limit the longest side, scale by a percentage, or fit inside a box. Images are never upscaled. |
| **Metadata and color** | Keep all metadata, remove only the GPS location, or strip everything. EXIF orientation is applied automatically, and colors are converted to sRGB so Display P3 photos don't come out washed out. |
| **Destination** | Save next to each original, or into a chosen folder that mirrors the source subfolders. |
| **Naming patterns** | `{name}`, `{ext}`, `{fmt}`, `{taken}`, `{date}`, `{w}`, `{h}`, `{n}`, with a live example as you type. |
| **Conflicts** | Skip, rename (`photo (1).jpg`) or overwrite. Two files in the same batch never collide. |
| **Fast** | Converts several files in parallel, with progress, an estimated time remaining and a cancel button. |
| **Reports** | Exports the analysis and conversion results to CSV, using your regional list separator so the file opens straight in Excel. |
| **English and Italian** | Follows the Windows display language, and you can switch language at any time without restarting. |

<p align="center">
  <img src="docs/images/converted.jpg" alt="Batch conversion finished, with a summary banner and per-file results" width="900" />
</p>

## Supported formats

| Format | Read | Write |
|---|:-:|:-:|
| JPEG, PNG, WebP, AVIF, JPEG XL, TIFF, BMP, GIF, ICO, TGA, JPEG 2000, QOI | ✓ | ✓ |
| HEIC / HEIF (iPhone photos) | ✓ | ✓ * |
| PSD (flattened image) | ✓ | – |
| SVG (rasterized) | ✓ | – |
| Camera RAW: DNG, CR2, CR3, NEF, NRW, ARW, ORF, RW2, RAF, PEF, SRW and more | ✓ † | – |

When the app starts, it checks which output formats the bundled codecs can actually write and only lists those.

\* HEIC output uses [libheif](https://github.com/strukturag/libheif) with the [kvazaar](https://github.com/ultravideo/kvazaar) HEVC encoder, both included in the app, so it works on any PC without the HEVC Video Extensions. Opening HEIC files is up to the viewer: Windows Photos needs those extensions for any HEIC file, including iPhone originals. HEIC files are written with 8-bit color and keep transparency (stored as an alpha image, as HEIF allows); 10-bit or HDR sources are reduced to 8 bits. With sRGB conversion on, HEIC files are written in sRGB; with it off, the original color profile (for example Display P3) is embedded. According to the metadata option, they keep the EXIF data (camera, date, exposure, GPS) and the XMP data such as rating, title and keywords.

† RAW files show their capture date, camera and GPS position when present, and converted copies keep EXIF metadata (camera, date, exposure, lens and GPS) according to the metadata option. Brightness can differ from the camera's own JPEG, because the RAW data is developed with the decoder's default settings.

## Getting started

1. Download [`ImageToImageConverter.exe`](https://github.com/dennidalpos/ImageToImageConverter/releases/latest/download/ImageToImageConverter.exe) from the [latest release](https://github.com/dennidalpos/ImageToImageConverter/releases/latest), or build it yourself (see below). It is a single self-contained file and doesn't need .NET to be installed. The executable isn't code-signed, so SmartScreen may warn you the first time you run it: choose **More info → Run anyway**.
2. Start it, then drag images or folders onto the window, or use **Add files…** / **Add folder…**.
3. Choose the output format and options in the right-hand panel, then click **Convert**.

The interface is available in English and Italian. It starts in Italian on Italian Windows and in English everywhere else; change it under **Language** in the settings menu (the gear button at the top right), which also holds the number of files converted in parallel. File sizes and dates follow your Windows regional settings rather than the interface language, as in other Windows apps: an English interface on Italian regional settings shows `35,1 KB`. CSV reports always use a plain `1234567` byte count and `yyyy-MM-dd HH:mm:ss` dates, whatever the region. Settings are saved in `%AppData%\ImageToImageConverter\settings.json`. For safety, the option to delete originals always resets to *keep originals* when the app starts.

**Keyboard shortcuts**

| Key | Action |
|---|---|
| `Ctrl+O` | Add files |
| `Ctrl+Shift+O` | Add folders |
| `Ctrl+F` | Search |
| `Space` | Check or uncheck the selected rows |
| `Del` | Remove the selected rows from the list |
| `Ctrl+Z` | Put the removed rows back |
| `Ctrl+Enter` | Convert |
| `Esc` | Cancel |

## Build from source

Requirements: Windows 10/11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
.\build.ps1              # runs the tests, then publishes dist\ImageToImageConverter.exe
.\build.ps1 -SkipTests
.\build.ps1 -Package     # also writes dist\ImageToImageConverter-<version>-win-x64.zip and prints SHA-256 hashes
```

For development:

```powershell
dotnet run --project src/ImageToImageConverter
dotnet test
.\tools\screenshots.ps1   # retakes docs/images/*.jpg from dist\ImageToImageConverter.exe (your settings are restored)
.\tools\close-check.ps1   # closes the exe mid-conversion and fails if any temp file is left (exit code 1)
```

## Project layout

```
src/ImageToImageConverter.Core/          engine: formats, scanning, inspection, output planning, conversion, reports
src/ImageToImageConverter/               WPF desktop app (MVVM, Fluent theme)
native/win-x64/                          bundled libheif + kvazaar DLL and third-party licenses
tests/ImageToImageConverter.Core.Tests/  xUnit tests, using images generated on the fly
tools/                                   build-libheif.ps1, IconGenerator, SampleImages, screenshot and close-check scripts
```

## Support

Found a bug? [Open an issue](https://github.com/dennidalpos/ImageToImageConverter/issues) with your Windows version, the steps you took, the source format and the error shown in the *Result* column. Please don't attach private photos; strip metadata or use a sample image instead.

## License

[MIT](LICENSE). Third-party components and their licenses are listed in [CREDITS.md](CREDITS.md).
