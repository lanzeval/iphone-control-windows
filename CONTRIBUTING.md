# Contributing

Use .NET 8 and PowerShell 7 on Windows. Build and run the offline tests with:

```powershell
pwsh -File scripts/Build.ps1 -Restore
```

Keep changes focused and include tests for report encoding, command validation, cancellation, and input-state transitions when those behaviors change. Hardware testing should identify the tested capability and outcome without publishing device identities.

Before sharing source, run `scripts/Export-Public.ps1` and inspect its source ZIP. Keep diagnostics, screenshots, phone content, device names/addresses, personal filesystem paths, credentials, and signing material out of commits and issues. The `.gitignore` file is a convenience, not a guarantee against a forced add.

Preserve existing license and third-party notices. Do not bundle a screen receiver or its binaries without separately reviewing its license.
