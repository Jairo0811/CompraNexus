<#
.SYNOPSIS
  Comprueba que la clave sa configurada localmente coincide con el contenedor SQL.
.DESCRIPTION
  SOLO LECTURA. No imprime las contrasenas, no modifica .env y no reinicia servicios.
  -CheckFileOnly valida archivos temporales sin acceder a Docker (util en CI).
#>
[CmdletBinding()]
param(
    [switch]$CheckFileOnly,
    [string]$EnvFile = ""
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$defaultEnv = Join-Path $root '.env'
if ([string]::IsNullOrWhiteSpace($EnvFile)) {
    $path = $defaultEnv
}
elseif ([IO.Path]::IsPathRooted($EnvFile)) {
    $path = [IO.Path]::GetFullPath($EnvFile)
}
else {
    $path = [IO.Path]::GetFullPath((Join-Path $root $EnvFile))
}

if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
    throw 'Falta .env. No se realizo ningun cambio.'
}

# No permitimos consultar el contenedor con un archivo distinto del .env
# efectivo que docker compose lee en la raiz del proyecto.
if (-not $CheckFileOnly -and
    [IO.Path]::GetFullPath($path) -ne [IO.Path]::GetFullPath($defaultEnv)) {
    throw 'La comprobacion con Docker solo admite el .env de la raiz.'
}

$content = [IO.File]::ReadAllText($path)
$matches = [regex]::Matches($content,
    '(?m)^[ \t]*MSSQL_SA_PASSWORD[ \t]*=[ \t]*(.*?)[ \t]*\r?$')
if ($matches.Count -ne 1) {
    throw 'Debe existir una sola linea MSSQL_SA_PASSWORD=... en .env.'
}
$localPassword = $matches[0].Groups[1].Value.Trim().Trim('"').Trim("'")
if ([string]::IsNullOrWhiteSpace($localPassword)) {
    throw 'MSSQL_SA_PASSWORD esta vacia en .env.'
}

# Una segunda copia dentro del mismo archivo puede sobrescribir la intencion
# del operador; fallamos cerrado antes de continuar.
if ($CheckFileOnly) {
    Write-Output 'Estructura de .env: OK. No se accedio a Docker ni se mostraron claves.'
    return
}

Push-Location $root
try {
    # Lee el valor vigente SIN imprimirse. Este dato es diferente de la clave
    # usada realmente por sa hasta que la consulta autenticada lo confirme.
    $runningPassword = (& docker compose exec -T sqlserver bash -c 'printf "%s" "$MSSQL_SA_PASSWORD"') -join ''
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($runningPassword)) {
        throw 'No se pudo leer la configuracion del contenedor SQL.'
    }
    if ($localPassword -cne $runningPassword) {
        throw ('DESALINEACION: .env y el contenedor SQL usan claves distintas. ' +
            'No reinicie la API ni cambie solo .env; sincronice ambos valores sin publicarlos.')
    }

    # Verifica que la clave del contenedor es aceptada REALMENTE por SQL Server.
    $sqlCheck = @'
set -eu
export SQLCMDPASSWORD="$MSSQL_SA_PASSWORD"
/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -b -d master -h -1 -W -Q "SELECT 'CONEXION_OK';"
'@
    # Windows PowerShell 5.1 puede introducir CRLF al enviar texto a stdin.
    # Con bash -s, esos CR pueden alterar set -eu e incluso SQLCMDPASSWORD,
    # provocando errores falsos de autenticacion. Enviamos solamente un script
    # codificado (NO contiene la clave) y lo ejecutamos con saltos LF.
    $unixScript = $sqlCheck.Replace("`r`n", "`n").Replace("`r", "`n")
    $encodedScript = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($unixScript))
    $result = (& docker compose exec -T sqlserver bash -lc "echo $encodedScript | base64 -d | bash") -join [Environment]::NewLine
    if ($LASTEXITCODE -ne 0 -or $result -notmatch 'CONEXION_OK') {
        throw 'SQL Server no acepta la clave sa del contenedor. No modifique .env a ciegas.'
    }

    Write-Host 'SQL: .env, contenedor y autenticacion real de sa coinciden. Sin cambios.'
    Write-Host 'Este chequeo no confirma que la clave no haya sido expuesta: rote sa si corresponde.'
}
finally {
    $localPassword = $null
    $runningPassword = $null
    Pop-Location
}
