$deadline = (Get-Date).AddMinutes(6)
$dll = "<unity-project>\Library\ScriptAssemblies\UnityAiTools.Editor.dll"
$baseline = (Get-Item $dll).LastWriteTime
Write-Host "baseline mtime: $baseline"
while ((Get-Date) -lt $deadline) {
    $now = (Get-Item $dll).LastWriteTime
    if ($now -gt $baseline) {
        Write-Host "RECOMPILED at $((Get-Date).ToString('HH:mm:ss')), mtime=$now"
        break
    }
    Start-Sleep -Seconds 4
}
if ((Get-Item $dll).LastWriteTime -le $baseline) { Write-Host "TIMEOUT: not recompiled in 6min" }
