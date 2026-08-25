$deadline = (Get-Date).AddMinutes(8)
$log = "$env:LOCALAPPDATA\Unity\Editor\Editor.log"
$dll = "<unity-project>\Library\ScriptAssemblies\UnityAiTools.Editor.dll"
$dll2 = "<unity-project>\Library\ScriptAssemblies\UnityAiTools.Tests.dll"
$start = Get-Date
Write-Host "watcher start $((Get-Date).ToString('HH:mm:ss'))"
while ((Get-Date) -lt $deadline) {
    if (Test-Path $dll) {
        Write-Host "FOUND $dll at $(Get-Date -Format HH:mm:ss), elapsed=$([int]((Get-Date)-$start).TotalSeconds)s"
        $i = Get-Item $dll
        Write-Host "mtime=$($i.LastWriteTime)"
        if (Test-Path $dll2) { Write-Host "TESTS dll OK" } else { Write-Host "TESTS dll MISSING" }
        break
    }
    if (((Get-Date) - (Get-Item $log).LastWriteTime).TotalSeconds -lt 5) {
        $tail = Get-Content $log -Tail 60 | Select-String -Pattern "error CS|AiTools|Compilation"
        if ($tail) {
            Write-Host "---log mentions---"
            $tail | ForEach-Object { $_.Line }
        }
    }
    Start-Sleep -Seconds 4
}
if (-not (Test-Path $dll)) { Write-Host "TIMEOUT: dll not found in 8min" }
