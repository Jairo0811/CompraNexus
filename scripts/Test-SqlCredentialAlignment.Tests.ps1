# Pruebas SIN Docker ni secretos reales (Windows PowerShell 5.1 / PowerShell 7)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$temp = Join-Path ([IO.Path]::GetTempPath()) ('compranexus-align-' + [guid]::NewGuid().ToString('N') + '.env')
$checker = Join-Path $PSScriptRoot 'Test-SqlCredentialAlignment.ps1'
try {
    [IO.File]::WriteAllText($temp, "MSSQL_SA_PASSWORD=SimuladaFuerte900!\r\nACCOUNTING_ENABLE_REMOTE_POSTING=false\r\n")
    $output = (& $checker -CheckFileOnly -EnvFile $temp) -join [Environment]::NewLine
    if ($output -notmatch 'Estructura de .env: OK' -or $output -match 'SimuladaFuerte') {
        throw 'Validacion de estructura insegura o fallida.'
    }

    foreach ($invalid in @(
        "ACCOUNTING_ENABLE_REMOTE_POSTING=false\r\n",
        "MSSQL_SA_PASSWORD=\r\n",
        "MSSQL_SA_PASSWORD=UnaFalsa1!\r\nMSSQL_SA_PASSWORD=OtraFalsa2!\r\n"
    )) {
        [IO.File]::WriteAllText($temp, $invalid)
        $failed = $false
        try { & $checker -CheckFileOnly -EnvFile $temp | Out-Null }
        catch { $failed = $true }
        if (-not $failed) {
            throw 'El validador acepto un .env inexistente, vacio o duplicado.'
        }
    }

    Write-Host 'Pruebas de alineacion (sin Docker): OK'
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
}
