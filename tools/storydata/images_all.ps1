# Logos and photos for the debuts and every start pack. Each step resumes where it stopped
# (logos.py caches what it fetched), so this can be rerun at any time.
#
#   powershell -File tools\storydata\images_all.ps1                  everything, one step after another
#   powershell -File tools\storydata\images_all.ps1 -Lane debuts     the debuts only (logos, photos)
#   powershell -File tools\storydata\images_all.ps1 -Lane 2000-2012  the start packs of those years
#
# Lanes can run side by side, one window each: an Archive index query takes up to a minute, so
# three lanes fetch about three times as much (each keeps its own pace).
param([string]$Lane = "all")
$ErrorActionPreference = "Continue"
Set-Location $PSScriptRoot
$py = ".\.venv\Scripts\python.exe"
$packs = Get-ChildItem out -Directory | Where-Object { $_.Name -match '^\d{4}-\d{2}-\d{2}$' } | Sort-Object Name
if ($Lane -match '^(\d{4})-(\d{4})$') {
    $from, $to = [int]$Matches[1], [int]$Matches[2]
    $packs = $packs | Where-Object { [int]$_.Name.Substring(0, 4) -ge $from -and [int]$_.Name.Substring(0, 4) -le $to }
}
$steps = @()
if ($Lane -in @("all", "debuts")) {
    $steps += @{ what = "debut team logos"; args = @("logos.py", "fetch", "out\debuts") }
    $steps += @{ what = "debut team logos into the game"; args = @("logos.py", "install", "out\debuts") }
    $steps += @{ what = "debut player photos (quick)"; args = @("logos.py", "photos", "out\debuts", "--quick") }
}
if ($Lane -ne "debuts") {
    foreach ($p in $packs) {
        $steps += @{ what = "$($p.Name) logos"; args = @("logos.py", "fetch", "out\$($p.Name)") }
        $steps += @{ what = "$($p.Name) logos into the game"; args = @("logos.py", "install", "out\$($p.Name)") }
        $steps += @{ what = "$($p.Name) photos (quick)"; args = @("logos.py", "photos", "out\$($p.Name)", "--quick") }
    }
}
if ($Lane -in @("all", "debuts")) {
    $steps += @{ what = "debut player photos (slow pass: the rest)"; args = @("logos.py", "photos", "out\debuts") }
}
$started = Get-Date
for ($i = 0; $i -lt $steps.Count; $i++) {
    $s = $steps[$i]
    $host.UI.RawUI.WindowTitle = "Fotos e logos [$Lane] - passo $($i + 1)/$($steps.Count): $($s.what)"
    Write-Host ""
    Write-Host "=== step $($i + 1)/$($steps.Count): $($s.what)   (running for $([int]((Get-Date) - $started).TotalMinutes) min)" -ForegroundColor Cyan
    & $py @($s.args)
}
$host.UI.RawUI.WindowTitle = "Fotos e logos [$Lane] - FINISHED"
Write-Host ""
Write-Host "FINISHED in $([int]((Get-Date) - $started).TotalMinutes) min" -ForegroundColor Green
