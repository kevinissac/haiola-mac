# Haiola Mac

A native macOS app and CLI for converting USFM, USFX, or USX Bible text into:

- **SQL** — `_vpl.sql` (verse text), `_lemma.sql` (Strong's numbers), `_conc.sql` (word concordance), `_isvl.sql` (per-verse HTML for the browserBible module)
- **HTML** — one page per chapter, browsable directly
- **VPL plain text** — one verse per line, prefixed with its book/chapter/verse reference (`_vpl.txt`), plus the same data as XML
- **Read-aloud scripts** — chapter-by-chapter plain text with verse numbers and notes stripped, for audio recording
- **browserBible module** — simple per-book/chapter HTML pages, a JSON word-search index, and lemma index, for use with a BrowserBible-style reader shell

It's a from-scratch Mac port of a slice of [Haiola](https://haiola.org), the Windows-only WinForms tool this functionality originally came from. The conversion logic itself (USFM/USFX/USX parsing, HTML/SQL generation) is a straight port of the original C# — only the handful of WinForms-specific calls (`MessageBox`, `Application.DoEvents`, `Application.ExecutablePath`) were replaced with console/cross-platform equivalents. Everything else (the multi-project batch GUI, epub/PDF/Sword/WordML/browser-Bible-frames output, etc.) was intentionally left out — this covers only the six output types above.

## Architecture

```
HaiolaEngine/     net8.0 class library — the ported conversion engine
HaiolaEngineCli/  net8.0 console app — thin CLI wrapping the engine, published self-contained
HaiolaMac/        Swift package (SwiftUI) — the native app, bundles the published CLI internally
build-app.sh       builds everything and assembles dist/Haiola.app
```

`HaiolaEngine/Engine/*.cs` are edited copies of files from the original Haiola repo's `BibleFileLib` (with WinForms calls stripped, plus a couple of real bug fixes found during porting). `HaiolaEngineCli/Program.cs` is new code that drives the engine — it mirrors the original Windows app's `PrepareSearchText`, `ConvertUsfxToPortableHtml`, and `WriteBrowserBibleModule` methods, including their error-recovery and stale-output-cleanup behavior.

The SwiftUI app doesn't call into .NET directly — it shells out to the published, self-contained CLI binary bundled at `Haiola.app/Contents/Resources/engine/haiola-convert`, streaming its stdout into the log view.

## Prerequisites

- macOS with Xcode (for the Swift toolchain — `swift build` is used directly, no `.xcodeproj`)
- .NET 8 SDK

Install the .NET 8 SDK via Homebrew if you don't have it:

```sh
brew install dotnet@8
```

## Build

```sh
git clone git@github.com:kevinissac/haiola-mac.git
cd haiola-mac
./build-app.sh
```

This publishes the engine as a self-contained `osx-x64` binary, builds the SwiftUI app in release mode, and assembles + ad-hoc code-signs `dist/Haiola.app`. Open it with:

```sh
open dist/Haiola.app
```

Re-run `./build-app.sh` any time you change source — it always does a full rebuild.

### Building pieces individually

```sh
# Engine + CLI only, for quick iteration on conversion logic
cd HaiolaEngineCli
dotnet build
dotnet bin/Debug/net8.0/haiola-convert.dll --input testdata/usfm --output /tmp/out --language-id eng

# SwiftUI app only
cd HaiolaMac
swift build -c release
```

## CLI usage

```
haiola-convert --input <dir> --output <dir> --language-id <code> [--translation-id <code>] [--book-order <file>]

  --input          Folder containing USFM (*.usfm) files, USX (*.usx) files, or a folder containing usfx.xml
  --output         Folder to write sql/, html/, vpl/, readaloud/, and browserBible/ output into
  --language-id    3+ letter language code (required)
  --translation-id Translation id (defaults to --language-id, must be 3+ characters)
  --book-order     Path to a bookorder.txt-style allowed-books list (defaults to the bundled one)
```

Re-running into the same `--output` folder clears each stage's previous contents first, so stale pages from a since-removed book won't linger.

## Known gaps vs. the Windows app

- **browserBible styling** — the original `latin.css`/`fallback.css` stylesheet and per-project cover image generation (`shrinkcover`) aren't in the source repo this was ported from, so browserBible output is structurally complete (HTML, SQL, JSON search index) but unstyled.
- USX input support round-trips through normalized USFM (matching how the original app does it) rather than converting directly.
