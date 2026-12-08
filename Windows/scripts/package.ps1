param([ValidatePattern('^windows-\d{4}\.\d{2}\.\d{2}(-[1-9][0-9]{0,6})?$')][string]$ReleaseTag=('windows-'+(Get-Date -Format 'yyyy.MM.dd')))
. "$PSScriptRoot/common.ps1"
& "$PSScriptRoot/build.ps1"
& "$PSScriptRoot/test.ps1" -NativeUi
$OrbitRelease=Join-Path $OrbitWindowsRoot ('artifacts/Orbit.Windows-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
Push-Location $OrbitWindowsRoot
try {
    Invoke-OrbitNative $OrbitDotnet @('publish',$OrbitProject,'-c','Release','-r','win-x64','--self-contained','true','--no-restore','-o',$OrbitRelease,'--nologo')
    $OrbitPublishedExe=Join-Path $OrbitRelease 'Orbit.Windows.exe'
    Invoke-OrbitNative $OrbitPublishedExe @('--self-test')
    Invoke-OrbitNative $OrbitPublishedExe @('--ui-smoke')
    Copy-Item -LiteralPath (Join-Path $OrbitWindowsRoot 'README.md') -Destination $OrbitRelease
    Copy-Item -LiteralPath (Join-Path $OrbitWindowsRoot 'THIRD-PARTY-NOTICES.md') -Destination $OrbitRelease
    Copy-Item -LiteralPath (Join-Path $OrbitWindowsRoot 'VERIFICATION.md') -Destination $OrbitRelease
    Copy-Item -LiteralPath (Join-Path $OrbitWindowsRoot 'licenses') -Destination $OrbitRelease -Recurse
    # Published files must not name the builder: source and PDB paths once embedded the Windows user folder.
    $privateNames=@($env:USERNAME,(Split-Path $env:USERPROFILE -Leaf))|Where-Object{$_ -and $_.Length -ge 3}|Select-Object -Unique
    $latin1=[Text.Encoding]::Latin1
    $needles=foreach($name in $privateNames){$latin1.GetString([Text.Encoding]::UTF8.GetBytes($name));$latin1.GetString([Text.Encoding]::Unicode.GetBytes($name))}
    $leaks=foreach($file in Get-ChildItem -LiteralPath $OrbitRelease -File -Recurse){
        $text=$latin1.GetString([IO.File]::ReadAllBytes($file.FullName))
        if($needles|Where-Object{$text.Contains($_,[StringComparison]::Ordinal)}){$file.FullName.Substring($OrbitRelease.Length+1)}
    }
    if($leaks){throw "Package files contain the local user name: $($leaks -join ', ')"}
    $identityRoots=@((Join-Path $OrbitRepoRoot 'Resources'),(Join-Path $OrbitWindowsRoot 'src/Orbit.Windows'),(Join-Path $OrbitWindowsRoot 'scripts'))
    $identityLines=foreach($root in $identityRoots){
        Get-ChildItem -LiteralPath $root -File -Recurse |
            Where-Object {$_.FullName -notmatch '[\\/](bin|obj)[\\/]'} |
            ForEach-Object{"$($_.FullName.Substring($OrbitRepoRoot.Length+1).Replace('\','/')) $((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)"}
    }
    $identityText=($identityLines|Sort-Object)-join "`n"
    $identityHash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identityText)))
    $baseCommit=(& git -C $OrbitRepoRoot rev-parse HEAD).Trim()
    $dirty=[bool]((& git -C $OrbitRepoRoot status --porcelain).Length)
    [ordered]@{releaseTag=$ReleaseTag;packageId=(Split-Path $OrbitRelease -Leaf);builtAtUtc=(Get-Date).ToUniversalTime().ToString('o');baseCommit=$baseCommit;workingTreeDirty=$dirty;sourceManifestSha256=$identityHash;runtime='win-x64';selfContained=$true}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $OrbitRelease 'BUILD-INFO.json') -Encoding utf8
    $OrbitArchive="$OrbitRelease.zip"
    Compress-Archive -LiteralPath $OrbitRelease -DestinationPath $OrbitArchive
    (Get-FileHash -LiteralPath $OrbitArchive -Algorithm SHA256).Hash | Set-Content -LiteralPath "$OrbitArchive.sha256" -Encoding utf8
    Invoke-OrbitNative $OrbitPublishedExe @('--verify-update-archive',$OrbitArchive,$ReleaseTag,(Get-Content -Raw -LiteralPath "$OrbitArchive.sha256").Trim())
    Write-Output "Package ready: $OrbitArchive"
} finally {Pop-Location}
