# WebNovelPack

WebNovelPack is a Windows desktop app for turning saved chapters and web serials into EPUB 3 books. I built it to keep up with ongoing stories without sorting hundreds of files or figuring out where the last volume ended.

![WebNovelPack library showing five fictional books and their saved chapter counts](assets/library.png)

The library tracks downloads, exports and reading progress separately. You can edit titles and metadata, preview the cleaned text, check chapter warnings and split a long series into volumes. When you reopen a book, unexported chapters are selected by default.

## Install on Windows x64

Download `WebNovelPack-1.3.0-win-x64.zip` from the [latest release](https://github.com/harrellk34/WebNovelPack/releases/latest). Extract the entire archive and run `WebNovelPack.exe` from the extracted folder. The portable build includes .NET and is unsigned. If you have the source code, use the build commands below.

The library and preferences live in `%LOCALAPPDATA%\WebNovelPack`. Use **Settings** to back up the library and **Recently Removed** to restore a book. Keep a separate copy of your exported EPUBs.

## Make a book

1. Choose **Add novel**, then **Import folder**. Put one chapter per file in the top level of the folder. Files sort naturally, so `2 - Harbor.md` comes before `10 - Crossing.html`.
2. Open the book and check the order and titles. Select chapters individually or enter a range such as `1-10,13,18-` and click **Set range**.
3. Choose **Export EPUB**, review the metadata and formatting, then choose **Create EPUB** and a destination folder. Existing files are never overwritten.

Reimport the same folder to add new filenames. WebNovelPack keeps cached chapters and edits, so changing an existing file on disk won't update its saved copy.

## Import formats and limits

- **Local files** support plain text (`.txt`), Markdown (`.md`, `.markdown`) and HTML (`.html`, `.htm`) up to 8 MiB per chapter. Keep images inside the import folder and use relative paths.
- **Web imports** work with static contents pages, articles and RSS or Atom feeds that link to readable posts on the same host. Only use sources that allow automated downloads. Paste a public HTTPS URL, confirm permission and choose **Find chapters**. Review the list and download the chapters before exporting.
- **Saved indexes** supply links only. Use **Import saved index** for listings and **Import folder** for chapter text. Royal Road and Scribble Hub require local chapter files.

The web importer checks robots.txt and expects UTF-8 over HTTPS on port 443 with public IPv4 access. It cannot sign in or run JavaScript. Feeds can omit older posts, and some sites load additional chapters interactively. Check the discovery report if the count looks low.

## Build and test

Install the .NET 10 SDK and run these commands from the repository root.

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release --no-build
dotnet run --project WebNovelPack.App -c Release
```

To create a self-contained Windows build, run `dotnet publish WebNovelPack.App -c Release -r win-x64 --self-contained true -o ..\WebNovelPack-win-x64`.

The app uses C#, Avalonia, SQLite, Html Agility Pack, Markdig and SkiaSharp. The xUnit tests use synthetic chapters and simulated web responses. Every export runs internal EPUB checks. For optional EPUBCheck validation, set `JAVA_HOME` to your JDK directory and `EPUBCHECK_JAR` to the full path of a trusted EPUBCheck JAR.

## License

WebNovelPack is available under the [MIT License](LICENSE). Third-party dependencies retain their own licenses.
