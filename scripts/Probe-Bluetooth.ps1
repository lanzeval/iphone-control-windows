$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime

function Await-WinRT($Operation, [Type]$ResultType) {
    $method = [System.WindowsRuntimeSystemExtensions].GetMethods() |
        Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } |
        Select-Object -First 1
    $task = $method.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
    if (-not $task.Wait(15000)) { throw 'Bluetooth capability query timed out.' }
    return $task.Result
}

$adapterType = [Windows.Devices.Bluetooth.BluetoothAdapter, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
$adapter = Await-WinRT ($adapterType::GetDefaultAsync()) $adapterType
if ($null -eq $adapter) { throw 'Windows returned no Bluetooth adapter.' }
$radioType = [Windows.Devices.Radios.Radio, Windows.System.Devices, ContentType=WindowsRuntime]
$radio = Await-WinRT ($adapter.GetRadioAsync()) $radioType
$result = [ordered]@{
    WindowsVersion = [System.Environment]::OSVersion.Version.ToString()
    RadioState = $radio.State.ToString()
    LowEnergySupported = $adapter.IsLowEnergySupported
    PeripheralRoleSupported = $adapter.IsPeripheralRoleSupported
    CentralRoleSupported = $adapter.IsCentralRoleSupported
    ClassicSupported = $adapter.IsClassicSupported
    Timestamp = (Get-Date).ToUniversalTime().ToString('o')
}
$json = $result | ConvertTo-Json
$json
if ($env:IPHONE_CONTROL_PROBE_OUTPUT) { $json | Set-Content -LiteralPath $env:IPHONE_CONTROL_PROBE_OUTPUT -Encoding UTF8 }
