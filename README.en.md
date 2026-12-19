# ZZZGG · Zenless Zone Zero "Gambling God" Blind Box Valuer

[简体中文](README.md) · [English](README.en.md) · [日本語](README.ja.md)

> Figure out what an unknown blind box is actually worth.

In Zenless Zone Zero's "Auction House" mode, four players bid on a blind box with unknown contents: a 12×10 grid holding a handful of collectibles, revealed only bit by bit through hints about outline, rarity, and category. **How much should you pay for it?** This program answers that.

It watches your screen, recognizes what has already been revealed on the board, infers what the hidden parts probably are, and produces an expected value. After each round it records the result and gradually calibrates each hall's probabilities toward the truth.

## What it does

- **Live in-round readout** — automatically recognizes every item on the board (rarity, outline, category), then computes expected value, conservative value, and a suggested bid cap
- **Reference valuation** — OCRs the range the game itself shows, so you can compare it with the program's estimate
- **Manual input** — fill in "total value" in the right-hand table; double-click to edit, and your input survives for the rest of the round
- **Settlement learning** — after a round it reads the settlement screen, records rarity counts and total cells used, updates the probabilities, and shows a profit/loss popup
- **Catalog** — all 355 collectibles, multi-select filters by outline / rarity / category, with the average value of the filtered set at the bottom
- **Languages** — 简体中文, 繁體中文, English, 日本語; language packs are external JSON files you can extend

## Quick start

1. Clone or unzip the project
2. Run `src/publish/ZZZGG.exe` (single file, no .NET install needed by you)
   - Requires: Windows 10/11 x64 with **.NET 9 Desktop Runtime**, **Windows App Runtime 1.7**, and the **64-bit Microsoft Access Runtime** (the `Microsoft.ACE.OLEDB.12.0` driver used to read `ZZZGG.accdb`; see below)
3. The program looks for `ZZZGG.accdb` in its parent directories; set the `DUKE_DB` environment variable to override
4. Launch the game in **Windowed** or **Borderless** mode (exclusive fullscreen cannot be captured); the program follows the UI by itself

## Missing the Access driver?

The app reads its item catalog and valuation models from `ZZZGG.accdb` through Microsoft's Access Database Engine (ACE OLEDB, provider `Microsoft.ACE.OLEDB.12.0`). Windows does not ship it. If the runtime is missing or only the 32-bit build is installed, the home, catalog and in-round pages now show a clear "Access database engine is missing" notice instead of crashing or silently doing nothing. Install it, then click **Retry** in the app.

1. Open Microsoft's official page: [Download and install Microsoft 365 Access Runtime](https://support.microsoft.com/office/download-and-install-microsoft-365-access-runtime-185c5a32-8ba9-491e-ac76-91cbe3ea09c9)
2. Under **Which language do you need?**, pick your language and click the **64 Bit Download** link (the official URL ends at `c2rsetup.officeapps.live.com/...ProductreleaseID=AccessRuntimeRetail...platform=x64`).
3. Run the downloaded installer and let it finish online (it is only a few MB because it is an online bootstrapper).
4. Click **Retry** in ZZZGG, or restart the app if the notice remains.

> **Why is the downloaded file called `OfficeSetup.exe` and described as Microsoft 365 and Office?**
> That is expected. Current Access Runtime releases share Office's Click-to-Run bootstrapper. The link carries the product ID `AccessRuntimeRetail`, so it installs only the Access Runtime (with the Access Database Engine OLEDB/ODBC/DAO interfaces), not the full Microsoft 365 / Office suite, and it does not replace an existing Office installation. The file should carry a valid Microsoft Corporation digital signature.

Notes:
- ZZZGG is an x64 app: install the **64-bit** Access Runtime. The 32-bit one still leaves the provider unregistered for this process.
- A 64-bit Microsoft 365 or Access 2016+ installation that already includes Access normally provides the driver; you do not need an extra runtime then.
- When another Click-to-Run Office is present, the runtime matches that Office's version.

## Layout

```
ZZZGG/
├─ ZZZGG.accdb          Database: 355 collectibles + rarity/category dictionaries + settings
├─ assets/
│  ├─ images/           355 collectible images (names match the ImageFile column)
│  └─ types/            6 category icons (file name = category name)
├─ src/                 C# WinUI3 application
│  ├─ Core/             Recognition & valuation engine (grid fitting, cell analysis, type matching, OCR)
│  ├─ Pages/            Main / In-round / Catalog / Settings
│  ├─ Services/         Settings, theme, i18n, probability store
│  ├─ languages/        External JSON language packs (copied next to the exe on publish)
│  └─ publish/          Build output
├─ tools/               Database build & import scripts (Python / PowerShell)
├─ build/publish.ps1    One-shot publish script
├─ docs/DEVELOPMENT.md  Development notes: how the recognition was tuned, every pitfall
└─ data/                Generated at runtime (settings / stats / probability), gitignored
```

## Where the data comes from

Collectible data is imported from the open-source [dukezzz catalog](https://github.com/) repository's `auction-catalog.json` by `tools/import_auction.py`, which also converts the icons to PNG under `assets/images/`. That repository is large (~950 MB) and is not vendored here; clone it into the project root if you need to re-run the import.

## Build from source

```powershell
# compile
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" `
  ZZZGG.csproj /t:Restore,Build /p:Configuration=Debug /p:Platform=x64

# publish the single-file build (copies languages/ next to the exe)
./build/publish.ps1
```

Requires the .NET 9 SDK, Windows App SDK 1.7, and Visual Studio (for the AppxPackage MSBuild tasks).

## Debug switches

| Environment variable | Effect |
|---|---|
| `DUKE_IMAGE=<path>` | Skip screen capture and replay an image as the "screen" |
| `DUKE_START=main\|auction\|catalog\|settings` | Start directly on a given page |
| `DUKE_DB=<accdb path>` | Point at a specific database file |
| `DUKE_ACE_PROVIDER=<provider>` | Debug only: use another provider name (set a nonexistent one to simulate a missing Access driver) |

## Known limitations

- Exclusive fullscreen cannot be captured — use windowed or borderless
- The reference valuation is OCR-based; unusual fonts or resolutions may fail to read it (it shows `—` when it does)
- Probabilities are *prior drop rates* and default to uniform; they need real play data to converge — which is exactly what "settlement learning" is for

## Credits

Special thanks to **@dotty77** for providing the data source ([dukezzz-pages-test](https://github.com/dotty77/dukezzz-pages-test)) — names, images, outlines, rarities, categories, and prices of all 355 collectibles come from that public catalog.

## Disclaimer

The probabilities used here are derived from a large amount of gameplay observation; this project has never touched the game's source code.

This project is for learning and personal research only, and is not affiliated with HoYoverse / Zenless Zone Zero.

On "full automation": **there is no plan to evolve this project into a fully automated bidding AI.** The current version contains no character-skill data, no bidding-strategy data, and no AI decision algorithms — it does one thing: turn the board you can see into a number. That space is left open; capable people are welcome to explore it.

## License

MIT
