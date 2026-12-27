# Run only freshly built or hash-verified StandbyLens executables.
param([Parameter(Mandatory)][string] $Executable)
$ErrorActionPreference = 'Stop'
$resolved = (Resolve-Path -LiteralPath $Executable).Path
foreach ($test in @('--self-test','--smoke --demo resume','--smoke --demo standby','--smoke --demo unavailable')) {
    $process = Start-Process -FilePath $resolved -WorkingDirectory (Split-Path $resolved) -ArgumentList $test -PassThru
    try {
        if (-not $process.WaitForExit(60000)) {
            $process.Kill()
            throw "Timed out running $test"
        }
        if ($process.ExitCode -ne 0) { throw "Exit $($process.ExitCode) running $test" }
        Write-Host "PASS extracted StandbyLens.exe $test"
    } finally {
        $process.Dispose()
    }
}
