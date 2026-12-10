# Offline observation wakeup benchmark

Run from repository root in PowerShell:

```powershell
$env:DOTNET_CLI_HOME="$PWD/.tools/dotnet-home"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:NUGET_PACKAGES="$PWD/.tools/nuget"
& ./.tools/dotnet/dotnet.exe run --project tests/IPhoneControl.FrameTests -c Release --no-restore
& ./.tools/dotnet/dotnet.exe run --project tests/IPhoneControl.FrameTests -c Release --no-restore -- --benchmark-observation
```

The benchmark warms up 20 observations, then measures 200. Each waits for a new
synthetic 32x32 PNG (110 bytes), with producer delays cycling through 1-13 ms.
The timer starts immediately before Publish and ends when the awaiting observer
receives the screenshot. Validation, frame copying, base64 conversion and OS
scheduling are included. This is not end-to-end device latency or UI performance.
No phone, live app, IPC endpoint, network or capture API is used.

Measurements on the Windows test machine, 2026-11-08, Release/net8.0:

| Implementation | p50 ms | p95 ms | p99 ms | max ms | mean ms |
|---|---:|---:|---:|---:|---:|
| Original 20 ms polling (measured before edit) | 14.991 | 24.662 | 29.031 | 31.067 | 12.941 |
| Async state-change signal | 0.027 | 0.120 | 0.183 | 0.396 | 0.045 |

Timing varies with scheduling and machine load. These measurements isolate
fresh-frame notification overhead and do not imply the same improvement for
physical device response. No timing thresholds are enforced in correctness tests.

Regression tests cover shared multi-observer wakeups, repeated subscriptions,
concurrent publishers, both clear paths, replacement generations, rejected old
producers, cancellation isolation, timeout recovery and JPEG-mode rejection.
Existing tests continue to cover frame age, original timestamps, byte ownership,
PNG validity, stream packets and private data paths.

