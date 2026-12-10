# Publishing the free GitHub release

Version 0.6.0-beta.1 is a free experimental Windows release. Start users at
[installation and usage](customer-setup.md), and explain the download files in
[public release files](public-release.md). Optional support does not unlock
features or change the software licenses.

The scripts below prepare and verify local artifacts. Publishing those artifacts
to GitHub is a separate step; a successful build does not mean they are online.

## Source-only export

Run from the project root:

```powershell
pwsh -File scripts/Build.ps1 -Restore
pwsh -File scripts/Export-Public.ps1 -Version 0.6.0-beta.1
```

`Export-Public.ps1 -CheckOnly` prepares and scans a review folder without making
an archive. A normal export produces a reviewed source folder, ZIP and checksum
under `artifacts/`. `SOURCE-MANIFEST.json` records relative paths, sizes and
SHA-256 hashes. Use the actual paths returned by the script.

The source export includes application, Bluetooth, agent, helper and test source;
build/publication scripts; documentation; notices; and the pinned UxPlay source
with the native bridge patch and recipe. It excludes Git history and identity
configuration, caches, output binaries, debug symbols, local logs, phone content,
credentials, pairing records, Apple developer images, Python virtual environments
and private research evidence. Historical sales-kit and installer folders are
not inputs to the current portable release.

A source-only export is not the runnable Windows download and does not contain
the complete native dependency source companion. GitHub's automatic **Source
code (zip)** and **Source code (tar.gz)** links also provide source snapshots,
not an application users can open directly.

## Build the complete portable release

Maintainers need PowerShell 7, the project's .NET SDK, a full Python interpreter
and the staged native build/source materials. These are build requirements;
users of the complete AirPlay download do not need those development tools.

Stage the native receiver and its exact corresponding-source materials using
the scripts under `native/airplay`. Keep the build's MSYS2 keyring and exact
cached signed binary packages available for offline verification. Stage the
isolated customer interpreter with:

```powershell
pwsh -File scripts/Stage-AirPlayPythonRuntime.ps1
```

Then run the combined release entry point. Replace `<FULL_PYTHON_EXE>` with a
full Python installation suitable for the native source tools; do not use the
minimal `python-runtime/python.exe` shipped to users.

```powershell
pwsh -File scripts/Build-EarlyAccess.ps1 -Restore -StableAssetNames `
  -Python "<FULL_PYTHON_EXE>" `
  -NativeRuntimeDirectory .tools/airplay/runtime `
  -MsysDirectory .tools/airplay/msys64 `
  -PythonRuntimeDirectory .tools/customer-runtime/runtime
```

The script reads the shared version from `Directory.Build.props`, requires
complete native sources and a valid portable Python inventory, and reruns
offline source/signature verification against the original build materials.
It binds native archive classification to the verified acquisition report's
SHA-256, builds into a fresh output directory with both runtimes, and runs the
source and binary exporters. The final result names the three ZIPs and their
hashes. `-StableAssetNames` prepares names suitable for linking from the GitHub
release; use the exact returned names and preserve their pairing.

The existing setup executable under the historical 0.5.2 sales kit embeds that
older payload. It is not a 0.6 installer and must not be renamed or uploaded as
one. The current user installation is the complete portable Windows ZIP.

## Upload all three matching assets

| Download | Purpose |
|---|---|
| Windows x64 ZIP | Runnable application, agent CLI, .NET, native AirPlay receiver, isolated Python/Pillow, helpers, guides and notices. |
| Application/helper source ZIP | Original source, tests, scripts and documentation for the same version. |
| Native corresponding-source ZIP | Exact native source archives, patches, recipes, Rust dependency sources, provenance and restoration instructions. |

Provide all three on the release page with their checksum files. Both source
downloads must remain available with equivalent access and no extra charge.
Users only need the Windows ZIP to run the app. Its `NATIVE-SOURCES.md` records
the matching native source filename and SHA-256. Extracting that companion into
the Windows folder restores `airplay-runtime/sources/` and the complete native
inventory. Read `READ-SOURCES.md` and the supplied recipes before rebuilding.

`CORRESPONDING-SOURCE-MANIFEST.json` records native source members;
`RELEASE-MANIFEST.json` records Windows files. The exporter verifies ZIP member
names and bytes against the reviewed hashes. `PRIVACY-REPORT.json` records the
scan scope and result without private matched values or the local publish path.

## Create clean Git history

Create the public repository from the reviewed source export. Do not initialize
the public history by committing the working checkout, used app folder or sales
kit. The checkout can contain untracked files that `.gitignore` does not exclude.

Before the first commit, inspect the complete staged file list. Set a neutral
project author and email explicitly for both **author** and **committer**, and
review the resulting commit metadata. Do not inherit a personal Git name,
email, signing identity, existing history or unrelated commit trailers. Never
put credentials in a remote URL, release description or command transcript.

The hosting GitHub account and release author remain visible on GitHub. Neutral
file and commit metadata does not make the repository anonymous. The support
link intentionally identifies the coin selected for this project; do not add
unrequested wallet, account or contact details.

Agent examples use `<INSTALL_FOLDER>`. Keep locally generated **This PC**
configuration, screenshots and agent conversation history out of the repository.

## Privacy and metadata checks

Build into a fresh publish folder. Release builds disable debug symbols and map
checkout source paths to a neutral prefix. Project-created ZIPs use normalized
entry timestamps and omit comments so local file modification history is not
carried into the public download. Preserve hash-pinned upstream archives and
their original attribution intact; their upstream metadata is not developer
machine metadata.

`Export-Binary.ps1` rejects unexpected files/directories, runtime data, symbols
and filesystem links. It validates corresponding-source completeness, binds
native/Python bytes to their reviewed inventories, and verifies copied and ZIP
bytes. Python expected hashes derive from pinned original archives and reviewed
generated files. Use `-ExtraForbiddenValues` for additional private identifiers
without storing those strings in project files.

The scanner checks UTF-8 and both UTF-16 orders/alignments for private paths and
common secret/device patterns. Compressed upstream native source archives are
hash/provenance-verified, not represented as text-scanned. Local bridge ZIP
members and Python files retain their normal scanning. Documented exceptions
for unchanged upstream CI paths, fixed self-test keys and format/algorithm
labels are restricted to exact paths, full hashes and rule categories. Local
build-root and extra private-value checks remain enforced.

For a manual review, use:

```powershell
pwsh -File scripts/Export-Binary.ps1 -CheckOnly `
  -PublishDirectory "<FRESH_PUBLISH_FOLDER>" `
  -NativeSourceReviewSha256 "<VERIFIED_ACQUISITION_REPORT_SHA256>"
```

The digest must identify the report actually verified for that build.
`Build-EarlyAccess.ps1` performs that verification and supplies the digest.
Automated scans have a defined scope and cannot prove that arbitrary files,
screenshots or logs added later contain no identifying information.

## Runtime notices and release scope

Keep `python-runtime/` and `airplay-runtime/` with the app. The complete AirPlay
download needs no separate Python, PowerShell, .NET SDK, pip, developer-image
preparation or USB trust. USB and experimental paired Wi-Fi remain optional
developer-service routes with their own setup requirements; see [mirroring](mirroring.md).
User-created environments, Apple images, pairing records and signing responses
are not distributed.

Preserve `runtime-licenses/`, project/Bluetooth notices, CPython's bundled terms,
Pillow's combined notices and both pinned Python archives. The original Windows
code and AirPlay Python bridge remain MIT; the separate developer-service
helpers and modified UxPlay receiver retain their GPL terms, and dependencies
retain their own licenses. Free distribution still requires the applicable
notices and matching source access.

Publish this as an experimental beta and state its actual validation scope.
The [0.6 verification record](VERIFICATION-0-6.md) reports offline checks and
synthetic timing measurements, not a new end-to-end live-phone latency test.
Earlier phone evidence covers one PC and iPhone. The app is unsigned; broader
hardware/network/client compatibility and independent fresh-PC acceptance
remain unverified. Windows firewall rules are tied to the receiver's actual
installed path; build/export scripts do not create or broaden those rules.

After upload, verify the public release page, installation links, asset names,
sizes and checksums, and that both source companions are available. Do not claim
publication succeeded solely because local export checks passed.
