param([string]$Dir)
$ErrorActionPreference = 'Stop'
Get-ChildItem (Join-Path $Dir '*.dll') | ForEach-Object {
  try {
    $a = [System.Reflection.Assembly]::ReflectionOnlyLoadFrom($_.FullName)
    "== " + $a.GetName().Name + " " + $a.GetName().Version
    $a.GetReferencedAssemblies() | ForEach-Object { "   -> " + $_.Name + " " + $_.Version }
  } catch {
    "!! " + $_.Exception.Message
  }
}
