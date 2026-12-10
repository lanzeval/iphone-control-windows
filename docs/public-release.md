# Public release files

iPhone Control is a free experimental Windows application. Open **Releases** on
this repository's main page to download a published beta and read its
version-specific notes.

| Release file | Who needs it |
|---|---|
| `*-win-x64.zip` | Users: extract all files and open `IPhoneControl.exe`. Includes the app, agent CLI, .NET and AirPlay runtimes, guides and notices. |
| `*-source.zip` | Developers: application/helper source, tests, build scripts and documentation for the release. |
| `*-win-x64-native-sources.zip` | Developers: corresponding native receiver/dependency sources, patches, recipes and provenance. Not required to run the app. |
| `*.sha256` or `SHA256SUMS*.txt` | Checksums for identifying the exact published downloads. |

GitHub also creates **Source code (zip)** and **Source code (tar.gz)** links.
Those are repository snapshots, not ready-to-run Windows applications. For a
complete native rebuild, also use the matching native source companion named
by the Windows download's `NATIVE-SOURCES.md`.

For installation, Bluetooth pairing, screen sharing and controls, start with
[installation and usage](customer-setup.md). For agent clients, use
[agent setup](agent-setup.md) and the app's **Agents → Open agent setup** dialog.

## Privacy when sharing files or reporting an issue

Use the reviewed release downloads. Do not share a working development checkout,
an app folder containing locally added captures, or your per-user runtime data.
Logs, pairing records, screenshots and generated agent configuration can contain
private information and are not intended for public upload.

The app's **More → Session check → Copy safe support summary** provides version
and readiness guidance without device names, paths, codes or phone images. Review
anything you add to an issue yourself. Use **Shareable template** in the agent
setup dialog for public examples; **This PC** includes your local installation
path so its commands work on your computer.

Automated release scans and hash checks have a defined scope. They do not prove
that arbitrary logs, screenshots or files added after extraction are safe to
publish. See [privacy](privacy.md) and [security boundaries](../SECURITY.md).

## License and optional support

The original application retains its MIT license. The separate GPL helpers,
native receiver and other dependencies retain their own licenses and notices.
Keep the matching source downloads available with the binary release at no
extra charge. See [the README's license section](../README.md#source-and-license).

Free to use. Optional support via the
[coin page](https://pump.fun/coin/7rakHU6w5DBaVBCDgfLoYRBSrdg7RbNZgmSG1eTfpump).
Support is not required for access or features.
