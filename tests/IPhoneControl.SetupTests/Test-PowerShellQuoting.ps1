param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$dotnetExe = Join-Path $projectRoot '.tools/dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnetExe)) { $dotnetExe = (Get-Command dotnet -ErrorAction Stop).Source }
$testDll = Join-Path $PSScriptRoot "bin/$Configuration/net8.0/IPhoneControl.SetupTests.dll"
if (-not (Test-Path -LiteralPath $testDll)) { throw 'Build IPhoneControl.SetupTests before running the parser check.' }
$fixtureJson = & $dotnetExe $testDll --powershell-fixtures
if ($LASTEXITCODE -ne 0) { throw 'Generating setup command fixtures failed.' }
$fixtures = $fixtureJson | ConvertFrom-Json
$checks = 0
foreach ($fixture in $fixtures) {
    foreach ($kind in @('codex', 'claude', 'status')) {
        $tokens = $null
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($fixture.$kind, [ref]$tokens, [ref]$errors)
        if ($errors.Count -ne 0 -or $ast.EndBlock.Statements.Count -ne 1) { throw "Unexpected PowerShell syntax in $kind fixture." }
        $pipeline = $ast.EndBlock.Statements[0]
        if ($pipeline.PipelineElements.Count -ne 1) { throw 'The path introduced an additional pipeline command.' }
        $command = $pipeline.PipelineElements[0]
        if ($command.Redirections.Count -ne 0) { throw 'The path introduced a redirection.' }
        $expected = switch ($kind) {
            codex { @('codex', 'mcp', 'add', 'iphone-control', '--', $fixture.path, 'mcp') }
            claude { @('claude', 'mcp', 'add', '--transport', 'stdio', '--scope', 'user', 'iphone-control', '--', $fixture.path, 'mcp') }
            status { @($fixture.path, 'status') }
        }
        if ($command.CommandElements.Count -ne $expected.Count) { throw "The $kind path split into additional arguments." }
        for ($index = 0; $index -lt $expected.Count; $index++) {
            $element = $command.CommandElements[$index]
            if ($element -is [System.Management.Automation.Language.CommandParameterAst]) { $value = $element.Extent.Text }
            elseif ($element -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $value = $element.Value }
            else { throw 'The path introduced a nonliteral expression.' }
            if ($value -cne $expected[$index]) { throw "PowerShell changed an argument in $kind fixture." }
        }
        if ($kind -eq 'status' -and $command.InvocationOperator -ne [System.Management.Automation.Language.TokenKind]::Ampersand) {
            throw 'The direct CLI example must invoke its quoted executable with &.'
        }
        $checks++
    }
}
Write-Output "PASS $checks commands parsed by PowerShell without executing them or changing client configuration."
