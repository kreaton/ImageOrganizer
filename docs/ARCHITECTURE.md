# How Image Organizer is built

This document is for developers. It describes the design, the components and every class. For what the app does and how to build it, see the [README](../README.md).

## Overview

```
┌─────────────────────── ImageOrganizer.Wpf (WPF) ────────────────────────┐
│ Program, App, Updater     MainWindow ── IWorkspace ──┐                  │
│ Settings, BuildInfo           │ holds                │ is all they see  │
│                               ▼                      ▼                  │
│ Panes: Files, Duplicates, Compare, Fix, Export, Statistics, SQL, Log,   │
│        Places, Scan                                                     │
│ Ui: PanelHost, FilePanel, PhotoViewer, MultiChoiceBox, QualityBox ...   │
└─────────────┬───────────────────────────────────────────────────────────┘
              │ uses
┌─────────────▼────────── ImageOrganizer.Core (no UI) ────────────────────┐
│ Indexing: Scanner → Extractor → DatabaseWriter     Schema               │
│ Geo: PlaceIndex, GeoIndex, KdTree3D                    │                │
│ Data: FileQuery, ChoiceList, Statistics                ▼                │
│ Operations: FileOps, Duplicates, FolderCompare ... ◄─► SQLite database  │
└─────────────────────────────────────────────────────────────────────────┘
```

| Project | Purpose | Depends on |
|---|---|---|
| `ImageOrganizer.Core` | Scanning, the database, places, and everything done with files | Microsoft.Data.Sqlite, MetadataExtractor, TagLibSharp, PdfPig, Magick.NET, NGeoNamesCore |
| `ImageOrganizer.Wpf` | The Windows app: the window, its panes, preview and map, settings, updates | ImageOrganizer.Core, WPF, WebView2, Velopack, Kreaton.DatePickers |
| `ImageOrganizer.Tests` | xUnit tests for Core | ImageOrganizer.Core |

## Design decisions

**The database is the centre.** A scan reads the files once and everything else works from the database, so it is quick even on a slow drive. Only what must touch files does: hashing, checking JPEGs, comparing with a folder, and the operations themselves.

**Core has no UI.** It reports through `IProgress`, stops through a `CancellationToken`, and takes the path of the database rather than an open connection. `Scanner.RunAsync` can be called by something other than the app, such as a service.

**One table per kind of metadata.** `files` has what every file has. `image_meta`, `media_meta`, `locations` and the others are keyed by `file_id` and have a row only where there is something to say. The view `file_view` joins them for queries written by hand. The README [lists the tables](../README.md#the-database).

**The schema only grows.** `Schema.Open` creates what is missing, adds columns that older databases lack, and makes `file_view` again. A database made by a newer schema version is refused.

**One filter for all.** `FileFilter` holds the criteria of the Files pane, and `FileQuery.BuildWhere` is the only place that turns them into SQL. Duplicates, Compare, Fix and Export take the same filter, so a new criterion works there too. It is a record, so two filters can be compared to see whether a list is out of date.

**Lists of values are text.** Extensions, kinds, cameras, makes and models are chosen as a `ChoiceList`: text such as `not jpg heic` that can be typed or ticked. The text is what counts, and the ticks are read from it. Words are separated by spaces; names, such as cameras, by commas.

**Files and rows change together.** `FileOps` keeps the database in step: a moved or renamed file keeps its row, a deleted file loses it, and a copy into a scanned folder gets one. Deleting always goes to the Recycle Bin.

**Plan first, then do.** A copy, move, rename or export is first a `FilePlan` that says where each file goes. The user sees the plan, and the same plan is carried out.

**Cloud files are left alone.** Opening an iCloud or OneDrive placeholder downloads it. `Extractor.IsCloudFile` recognises them by their attributes, and their contents are read only when the user has allowed it.

**A database moves with its folder.** Paths are absolute, but a scanned folder in the database's own folder is also stored relative to it. `DatabaseLocation.FollowMove` updates the paths when the database is opened at a new place.

**Panes don't know each other.** Each is a control that sees the window only as an `IWorkspace`. What one pane needs from another, such as the filter, goes through that.

**Little network traffic.** The app contacts GitHub for updates, OpenStreetMap for map tiles, and GeoNames when the user downloads its files. Places are looked up on the PC.

## ImageOrganizer.Core

### Indexing

| Class | File | Responsibility |
|---|---|---|
| `Scanner` | `Scanner.cs` | Scans a folder tree into the database: one thread lists folders, several workers read metadata, one writer stores it |
| `ScanOptions`, `ScanProgress`, `ScanPhase`, `ScanResult` | `Model.cs` | What to scan and how, how far it is, and how it went |
| `FoundFile`, `ProcessedFile`, `GpsPosition` | `Model.cs` | A file as listed, the same with its metadata read, and a position (internal) |
| `Extractor` | `Extractor.cs` | Reads the metadata of one file with the library that fits it, and recognises cloud placeholders (internal) |
| `MediaDates` | `MediaDates.cs` | Collects the dates and GPS position in a photo's or video's metadata, and picks the best date (internal) |
| `PhotoDate`, `DateCandidate`, `ResolvedDate` | `PhotoDate.cs` | Parses dates, and chooses the earliest plausible one |
| `FileContent`, `ContentKind` | `FileContent.cs` | Tells what a file is from its first bytes, which extension fits, and whether a JPEG is complete |
| `FileKinds` | `FileKinds.cs` | Sorts extensions into kinds (image, video ...) and says which reader handles them |
| `ImageQuality`, `QualityReport` | `ImageQuality.cs` | Measures sharpness, brightness and contrast, makes the *dHash* fingerprint, and makes thumbnails |
| `Schema` | `Schema.cs` | The tables and `file_view`, opening a database, cancelling a query, and how dates are written |
| `DatabaseWriter` | `DatabaseWriter.cs` | Stores scanned files with prepared commands (internal) |
| `DatabaseLocation`, `FolderMove` | `DatabaseLocation.cs` | Where a folder's database is, and following folders that were moved |
| `DriveProbe`, `DriveDescription` | `DriveProbe.cs` | Asks Windows what kind of drive it is, and how many files to read at once |
| `Format` | `Format.cs` | Byte counts as text |

### Data

| Class | File | Responsibility |
|---|---|---|
| `FileRow` | `FileQuery.cs` | One file as the lists show it |
| `FileFilter` | `FileQuery.cs` | The criteria of the Files pane. Empty properties don't filter |
| `FileQuery` | `FileQuery.cs` | Finds and counts files by a filter, and gives the values that the filter boxes offer |
| `ChoiceList` | `ChoiceList.cs` | Several values as text, any of which fits, or all others after `not`. Reads and writes that text |
| `CameraChoices`, `CameraInfo`, `CameraSelection` | `CameraChoices.cs` | What Camera, Make and Model offer, given what is chosen in the other two, and what a new choice takes out of them |
| `QualityFilter`, `QualityLabels` | `QualityFilter.cs` | The Quality criterion: labels and limits |
| `ConditionBuilder` | `ConditionBuilder.cs` | Makes the SQL condition of the SQL box from columns, comparisons and values |
| `ViewColumn`, `ColumnType`, `ConditionOperator`, `Condition` | `ConditionBuilder.cs` | The parts it works with: a column of `file_view` and its type, a comparison, and one condition |
| `Statistics` | `Statistics.cs` | The queries of the Statistics pane, the scanned folders, and read-only SQL typed by the user |
| `RootInfo`, `Overview`, `KindStat`, `ExtensionStat`, `FileStat`, `FolderStat`, `YearStat`, `MonthStat`, `PlaceStat`, `CountStat`, `ContentStat`, `CameraStat`, `ErrorStat` | `Statistics.cs` | One row each of those results |
| `JsonFile<T>` | `JsonFile.cs` | Keeps an object in a JSON file. Saves in one step and keeps a damaged file |

### Operations

| Class | File | Responsibility |
|---|---|---|
| `FileOps` | `FileOps.cs` | Plans and carries out copy, move and rename, and deletes, keeping the database in step |
| `OperationProgress`, `OperationResult` | `FileOps.cs` | How far an operation is, and how it went, with a log line per file |
| `PlannedMove`, `PlanSkip` | `FileOps.cs` | Where one file goes, or why it is left out |
| `FilePlan` | `FilePlan.cs` | Where all the files go, and what that adds up to |
| `ExportPlan`, `ExportRequest`, `ExportFiles` | `ExportPlan.cs` | The plan of an export, made from a request. Equal requests give the same plan |
| `NamePattern`, `PatternDate` | `NamePattern.cs` | Turns patterns such as `{yyyy}\{mm}` into folder and file names |
| `Duplicates`, `DuplicateGroup`, `DuplicateKeys` | `Duplicates.cs` | Groups files that share chosen properties, or photos that look alike, and hashes probable copies |
| `FolderCompare`, `FolderComparison`, `CompareBy` | `FolderCompare.cs` | Finds which files another folder has too, and checks them again before deleting |
| `FileHashes`, `HashJob` | `FileHashes.cs` | Hashes files (SHA-256), several at a time, and stores the hashes (internal) |
| `Fixes`, `DateFix`, `ExtensionFix` | `Fixes.cs` | Finds and corrects wrong dates and extensions, and finds invalid files |
| `Locations` | `Locations.cs` | Gives positions already in the database their places |
| `RecycleBin` | `RecycleBin.cs` | Sends files to the Recycle Bin through the Windows shell |

### Geo

These are in the namespace `ImageOrganizer.Core.Geo`.

| Class | File | Responsibility |
|---|---|---|
| `PlaceIndex` | `PlaceIndex.cs` | The index as the app uses it: its sources, one load at a time in the background, and the locator |
| `IPlaceLocator`, `PlaceLocator`, `PlaceInfo` | `PlaceLocator.cs` | Turns a position into the nearest place. Safe to call from several threads |
| `GeoData` | `GeoData.cs` | Where the GeoNames files and the saved index are |
| `GeoIndex` | `GeoIndex.cs` | Builds, saves and searches the index: position to place, and name to place |
| `GeoPlace`, `ReverseResult`, `NameResult` | `GeoIndex.cs` | A place, and the results of the two searches |
| `NameNormalizer` | `GeoIndex.cs` | Search keys without case and accents, with the Danish ways to write æ, ø and å |
| `GeoSources`, `SourceSet`, `SourcePart`, `SourceKind` | `GeoSources.cs` | Finds out which GeoNames files a list of folders, .zip and .txt files holds |
| `GeoNamesDownload` | `GeoNamesDownload.cs` | Downloads files from geonames.org |
| `KdTree3D` | `KdTree3D.cs` | Finds the nearest points on the globe quickly |
| `SphereMath`, `Vec3` | `SphereMath.cs` | Distances and bearings on the globe |
| `FeatureCodes` | `FeatureCodes.cs` | English names for GeoNames feature codes |

`AppFolders` (`AppFolders.cs`), in the project's root, says where the app keeps its data and moves data left by older versions.

## ImageOrganizer.Wpf (the app)

| Class | File | Responsibility |
|---|---|---|
| `Program` | `Program.cs` | Entry point. Runs Velopack's hooks first, warns when the app is already open, then runs the app and installs a waiting update |
| `App` | `App.xaml(.cs)` | The WPF application and the styles that the windows share |
| `MainWindow` | `MainWindow.xaml(.cs)` | Title bar, panes and progress line. Opens the database, runs one long operation at a time, and deletes, transfers and exports files from any list |
| `IWorkspace` | `IWorkspace.cs` | What a pane may use of the window |
| `MainWindow` | `MainWindow.Workspace.cs` | How the window implements it |
| `PlanWindow`, `PlanMode` | `PlanWindow.xaml(.cs)` | Asks where files go or what they are called, and shows the plan |
| `QueryBuilderWindow` | `QueryBuilderWindow.xaml(.cs)` | Builds a condition for the SQL box |
| `Notifier`, `ColumnGroupItem`, `ColumnItem`, `ClauseItem` | `QueryBuilderWindow.xaml.cs` | The items in its lists |
| `DownloadWindow` | `DownloadWindow.xaml(.cs)` | Downloads GeoNames files |
| `AboutWindow` | `AboutWindow.xaml(.cs)` | Version, credits, and "Check for updates" |
| `Settings` | `Settings.cs` | What is remembered between runs, in `settings.json` |
| `BytesConverter` | `Converters.cs` | Shows byte counts in lists as "1.5 GB" while they sort as numbers |
| `BuildInfo` | `BuildInfo.cs` | Version, commit and build time, stamped in by `Directory.Build.props` |
| `Updater` | `Updater.cs` | The only place that checks for, downloads and installs updates |

### Panes

Each is a `UserControl` in `Panes`, connected to the window by `Attach(IWorkspace)`.

| Class | File | Responsibility |
|---|---|---|
| `FilesPane` | `FilesPane.xaml(.cs)`, `FilesPane.Preview.cs` | The criteria, the files that fit them, and the buttons for those. `CurrentFilter` is the filter that other panes use |
| `DuplicatesPane` | `DuplicatesPane.xaml(.cs)`, `DuplicatesPane.Preview.cs` | Groups of copies or look-alikes, as thumbnails or a list |
| `ComparePane` | `ComparePane.xaml(.cs)` | Which files another folder has too |
| `FixPane` | `FixPane.xaml(.cs)` | Wrong dates, wrong extensions and invalid files |
| `ExportPane` | `ExportPane.xaml(.cs)` | Copies or moves a library into folders made from a pattern |
| `StatisticsPane` | `StatisticsPane.xaml(.cs)` | Statistics, each section read when it is first shown |
| `SqlPane` | `SqlPane.xaml(.cs)` | Read-only queries, typed or from examples |
| `LogPane` | `LogPane.xaml(.cs)` | What was changed in this session |
| `PlacesPane` | `PlacesPane.xaml(.cs)` | The GeoNames files and the index made from them |
| `ScanPane` | `ScanPane.xaml(.cs)` | What to scan and how, which database, and the folders scanned before |

### Ui

| Class | File | Responsibility |
|---|---|---|
| `MultiChoiceBox` | `MultiChoiceBox.xaml(.cs)` | A box for a `ChoiceList`: type the values or tick them. Used for Extensions, Kinds, Camera, Make and Model |
| `QualityBox` | `QualityBox.xaml(.cs)` | The Quality criterion: presets, labels and limits |
| `MeasureRange` | `MeasureRange.xaml(.cs)` | A lower and an upper limit, on a slider with two handles |
| `FilesFilterChoice` | `FilesFilterChoice.cs` | "Only files matching the Files filters", the same on every pane that has it |
| `FileGrid` | `FileGrid.cs` | The columns that the lists of files share |
| `PlanRow` | `PlanRow.cs` | A file in the list of what will be done |
| `PanelHost`, `PanelParts`, `PanelSettings` | `PanelHost.cs` | Puts the preview and map beside a pane's list or in their own window, and remembers which |
| `FilePanel` | `FilePanel.xaml(.cs)` | The preview above the map |
| `PanelWindow` | `PanelWindow.cs` | The window for a panel of its own |
| `PhotoViewer` | `PhotoViewer.cs` | Full-screen photos |
| `ImageLoader` | `ImageLoader.cs` | Decodes a photo and turns it upright |
| `DuplicateGroupItem`, `ThumbItem` | `DuplicateThumbs.cs` | A group on the Duplicates pane and its thumbnails, which are loaded when first shown |
| `Monitors`, `MonitorInfo` | `Monitors.cs` | The connected screens and their names |
| `Shell` | `Shell.cs` | Opens files and folders in Windows |

The map is a web page, `Map/map.html`, with Leaflet, shown in a WebView2.

## How things flow

**A scan.** `ScanPane` calls `Scanner.RunAsync`. One task lists the folders and skips files whose size and modified date haven't changed. Workers call `Extractor.Process` on the rest, and look up the place of each GPS position. One writer stores the results through `DatabaseWriter`, in batches of 500 files or 2 seconds. The steps are joined by bounded queues, so a slow one holds the others back rather than filling the memory. At the end, rows of files that are gone are removed, except in folders that couldn't be read. A cancelled scan keeps what it has read and removes nothing.

**A search.** `FilesPane.CurrentFilter` reads the boxes into a `FileFilter`. `FileQuery.Find` turns it into SQL with parameters and returns at most 100,000 `FileRow`s, and the total. The list, the map and the preview then show them.

**The camera boxes.** `FileQuery.Cameras` gives each camera in the database with its make and model, by the same SQL expressions that the list shows and the filter compares. `CameraChoices` works out from them what each `MultiChoiceBox` offers: what goes with the other two boxes, in alphabetical order with `(none)` last. When the user chooses something (`Chosen`), `Follow` takes out of the other two what no longer fits, so the three can't contradict each other. Ticking one rewrites the text, such as `Apple iPhone 6, Canon EOS 5D`, and `BuildWhere` parses that text into `IN` or `NOT IN`, ignoring case.

**A long operation.** A pane calls `IWorkspace.RunBusy`, which disables the panes, shows the progress line with **Cancel**, and allows one operation at a time. Closing the window meanwhile cancels the operation first, and then closes.

**A change to files.** After an operation, `LogResult` writes to the Log, and `DatabaseChanged` makes the panes read what they show of the database again. Each list has its own `FileRow`s, so `FollowMoves` gives them the new paths and `RemoveFiles` takes out what is gone.

**Opening a database.** `MainWindow.OpenDatabase` follows a moved folder, remembers the database in the settings, and empties the lists if it is another one, because the same id then means another file. A new database is made only by a scan.

**An update.** `Updater` downloads a new version in the background at the start. It is installed after the app has closed, and not while another copy is open.

## Adding a filter

1. Add a property to `FileFilter` that is null when it doesn't matter. Its type must compare by value, or `IsEmpty` and the check for changed criteria stop working: a string or a record, not a list.
2. Turn it into SQL in `FileQuery.BuildWhere`. Pass values through `Param`, never in the text. For several values, use `AddChoices`.
3. Add its box to `FilesPane.xaml`, read it in `CurrentFilter`, and empty it in `ClearFilter`.
4. If the box offers values from the database, add the column to `FileQuery.Values` and fill the box in `LoadValues`.
5. Add a test, and update the README's table of boxes.

## Adding a pane

1. Make a `UserControl` in `Panes` with an `Attach(IWorkspace)` method. Use the window only through that.
2. Add a `TabItem` for it in `MainWindow.xaml`, and call `Attach` in the constructor. Its word on the title bar comes by itself.
3. If it lists files, give it `Clear`, `FollowMoves` and `RemoveFiles`, and call them from `ClearLists`, `FilesMoved` and `RemoveFromLists`.
4. Run anything slow through `RunBusy`, and call `DatabaseChanged` after changing the database.
5. Update the README's table of panes.

## Changing the database

- A new table or index goes in `Schema.CreateSql`, and a new column of `file_view` in `ViewSql`. Both reach older databases by themselves.
- A new column in an existing table also needs an `ALTER TABLE` in `Schema.Open`.
- Raise `Schema.ExtractorVersion` when files must be read again to fill it. The next rescan then reads every file.
- Raise `Schema.Version` only when older versions of the app must not open the database.
- Offer a new column of `file_view` in `ConditionBuilder`, and list it in the README.

## Tests

| Class | Covers |
|---|---|
| `ScannerTests` | Rescans, best dates, places, content problems, cameras, and filters together |
| `CameraChoicesTests` | Camera, make and model following each other |
| `RobustnessTests` | Folders that can't be read, a database that can't be written to, and cancelling |
| `PhotoDateTests` | Which date is chosen, and the forms of date that are understood |
| `FileContentTests` | Recognising contents, and cut-off JPEGs |
| `ImageQualityTests` | The quality check, and finding photos by it |
| `DatabaseLocationTests` | Finding a folder's database, and following folders that were moved |
| `ChoiceListTests` | Reading and writing lists of values and names, ticking, and finding files by them |
| `ConditionBuilderTests` | The SQL that conditions become |
| `JsonFileTests` | Settings that survive crashes, damage and locked files |
| `OperationTests` | Duplicates, fixes, rename, copy, move and delete, with the database in step |
| `LookAlikeTests` | The fingerprint and the groups made by it |
| `FolderCompareTests` | Comparing with another folder, and never counting a file as its own copy |
| `ExportPlanTests` | What an export takes and leaves out |
| `NamePatternTests` | Patterns and their tokens |
| `GeoIndexTests`, `GeoSourcesTests`, `PlaceIndexTests` | Finding places, the GeoNames files, and loading the index |
| `KdTreeTests`, `SphereMathTests` | The mathematics under it |
| `AppFoldersTests` | Moving data from older versions |
| `DateDiffersTests` | When the File date column says *differs* (in `AppFoldersTests.cs`) |

`TestFolder` is a temporary folder to scan, `TestJpeg` makes small JPEGs with chosen metadata, and `TestData` makes small GeoNames files. No test needs real photos or the network. The app itself has no tests.
