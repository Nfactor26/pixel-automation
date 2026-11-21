param([string]$Runner = ".builds/Debug/Runner/net10.0-windows", [switch]$SkipPathRegressionProbes)

$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$cli = Join-Path $repo "src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll"
if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) {
    $cliProject = Join-Path $repo "src/Pixel.Automation.Authoring.Cli/Pixel.Automation.Authoring.Cli.csproj"
    throw "Authoring CLI prerequisite is missing: '$cli'. Build it first with: dotnet build '$cliProject' -c Debug"
}
$scratchParent = Join-Path $repo ".builds/t11-verification"
$scratchParentExisted = $false

function Assert-NoLinksInPath([string]$path, [string]$label) {
    $fullPath = [System.IO.Path]::GetFullPath($path)
    $volumeRoot = [System.IO.Path]::GetPathRoot($fullPath)
    $relative = [System.IO.Path]::GetRelativePath($volumeRoot, $fullPath)
    $cursor = $volumeRoot
    foreach ($part in $relative.Split([System.IO.Path]::DirectorySeparatorChar, [System.StringSplitOptions]::RemoveEmptyEntries)) {
        $cursor = Join-Path $cursor $part
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { throw "$label contains a link or junction at '$cursor'." }
        }
    }
}

$runnerPath = [System.IO.Path]::GetFullPath((Join-Path $repo $Runner))
$scratchParent = [System.IO.Path]::GetFullPath($scratchParent)
Assert-NoLinksInPath $repo "Repository path"
Assert-NoLinksInPath $runnerPath "Runner path"
Assert-NoLinksInPath $scratchParent "Scratch parent"
$scratchParentExisted = Test-Path -LiteralPath $scratchParent -PathType Container
$runner = (Resolve-Path -LiteralPath $runnerPath).Path
$pathProbeSummaries = [System.Collections.Generic.List[object]]::new()
if (-not $SkipPathRegressionProbes) {
$pathRegressionParent = Join-Path $repo "t11-path-regressions"
Assert-NoLinksInPath $pathRegressionParent "Path regression parent"
$pathRegressionParentExisted = Test-Path -LiteralPath $pathRegressionParent -PathType Container
if (-not $pathRegressionParentExisted) { New-Item -ItemType Directory -Path $pathRegressionParent | Out-Null }
$pathRegressionRoot = Join-Path $pathRegressionParent ("fixture-" + [guid]::NewGuid().ToString("N"))
$pathRegressionOwned = $false
$pathRegressionFailure = $null
$pathRegressionCleanupFailures = [System.Collections.Generic.List[string]]::new()
$probeWatch = $null
$probeWatchId = $null
$probeRepo = $null
$probeHarness = $null
$probeScript = $null
$probeInvoker = $null
$probeLink = $null
$traversalRepo = $null
$traversalHarness = $null
$traversalRunner = $null
$traversalScratch = $null
$traversalSource = $null
$traversalSentinel = $null
$traversalScript = $null
$startupScript = $null
$buildsJunction = $null
$watcher = $null
$watchId = $null
try {
    $pathRegressionOwned = $true
    New-Item -ItemType Directory -Path $pathRegressionRoot | Out-Null
$runnerTarget = Join-Path $pathRegressionRoot "runner-target"
$scratchTarget = Join-Path $pathRegressionRoot "scratch-target"
$runnerJunction = Join-Path $pathRegressionRoot "runner-junction"
$scratchJunction = Join-Path $pathRegressionRoot "scratch-junction"
$startupRepo = Join-Path $pathRegressionRoot "startup-repo"
$startupHarness = Join-Path $startupRepo "src/Unit.Tests/Pixel.Automation.Authoring.T11Harness"
$buildsTarget = Join-Path $pathRegressionRoot "builds-target"
$buildsJunction = Join-Path $startupRepo ".builds"
$startupScript = Join-Path $startupHarness "verify-t11-cli.ps1"
New-Item -ItemType Directory -Path $runnerTarget,$scratchTarget | Out-Null
New-Item -ItemType Junction -Path $runnerJunction -Target $runnerTarget | Out-Null
New-Item -ItemType Junction -Path $scratchJunction -Target $scratchTarget | Out-Null
    foreach ($probe in @(@{ Path = $runnerJunction; Label = "Runner path"; Target = $runnerTarget }, @{ Path = $scratchJunction; Label = "Scratch parent"; Target = $scratchTarget })) {
        $probeFailure = $null
        $probeSnapshotFailures = [System.Collections.Generic.List[string]]::new()
        $probeTargetChangeFailures = [System.Collections.Generic.List[string]]::new()
        $probeCleanupStart = $pathRegressionCleanupFailures.Count
        $beforeEntries = @(Get-ChildItem -LiteralPath $probe.Target -Force | Select-Object -ExpandProperty Name)
        $probeRepo = Join-Path $pathRegressionRoot ($probe.Label.Replace(' ', '-'))
        $probeHarness = Join-Path $probeRepo "src/Unit.Tests/Pixel.Automation.Authoring.T11Harness"
        $probeScript = Join-Path $probeHarness "verify-t11-cli.ps1"
        $probeInvoker = Join-Path $probeHarness "invoke-startup.ps1"
        New-Item -ItemType Directory -Path $probeHarness -Force | Out-Null
        Copy-Item -LiteralPath $PSCommandPath -Destination $probeScript
        @"
try {
    & '$($probeScript.Replace("'", "''"))' -Runner runner -SkipPathRegressionProbes
    exit `$LASTEXITCODE
}
catch {
    [Console]::Out.WriteLine(`$_.Exception.Message)
    exit 1
}
"@ | Set-Content -LiteralPath $probeInvoker
        if ($probe.Label -eq "Runner path") { New-Item -ItemType Junction -Path (Join-Path $probeRepo "runner") -Target $probe.Path | Out-Null }
        else {
            New-Item -ItemType Directory -Path (Join-Path $probeRepo ".builds") | Out-Null
            New-Item -ItemType Junction -Path (Join-Path $probeRepo ".builds/t11-verification") -Target $probe.Path | Out-Null
        }
        $probeWatch = [System.IO.FileSystemWatcher]::new($probe.Target)
        $probeWatch.IncludeSubdirectories = $true
        $probeWatchId = "t11-watch-" + [guid]::NewGuid().ToString("N")
        try {
            Register-ObjectEvent -InputObject $probeWatch -EventName Created -SourceIdentifier $probeWatchId | Out-Null
            Register-ObjectEvent -InputObject $probeWatch -EventName Changed -SourceIdentifier ($probeWatchId + "-changed") | Out-Null
            $probeWatch.EnableRaisingEvents = $true
            $probeOutput = & pwsh -NoProfile -File $probeInvoker 2>&1
            $probeExit = $LASTEXITCODE
            $probeDiagnostic = ($probeOutput | Out-String).Trim()
            $events = @(Get-Event -SourceIdentifier $probeWatchId -ErrorAction SilentlyContinue) + @(Get-Event -SourceIdentifier ($probeWatchId + "-changed") -ErrorAction SilentlyContinue)
            $expectedJunction = if ($probe.Label -eq "Runner path") { Join-Path $probeRepo "runner" } else { Join-Path $probeRepo ".builds/t11-verification" }
            $expectedLabel = if ($probe.Label -eq "Runner path") { "Runner path" } else { "Scratch parent" }
            $expectedDiagnostic = "$expectedLabel contains a link or junction at '$expectedJunction'."
            if ($probeExit -eq 0 -or $probeDiagnostic -cne $expectedDiagnostic) { $probeFailure = "$($probe.Label) startup returned an unexpected result. Expected '$expectedDiagnostic', exit nonzero. Actual exit=$probeExit message='$probeDiagnostic'." }
            elseif ($events.Count -gt 0) { $probeFailure = "$($probe.Label) startup wrote through junction '$($probe.Path)'." }
            else { $pathProbeSummaries.Add([pscustomobject]@{ probe = "$($probe.Label)-startup"; exitCode = $probeExit; diagnostic = $probeDiagnostic.Trim(); watcherEvents = $events.Count; targetUnchanged = $true }) }
        }
        finally {
            if ($probeWatch) { $probeWatch.EnableRaisingEvents = $false; $probeWatch.Dispose(); $probeWatch = $null }
            Unregister-Event -SourceIdentifier $probeWatchId -ErrorAction SilentlyContinue
            Unregister-Event -SourceIdentifier ($probeWatchId + "-changed") -ErrorAction SilentlyContinue
            Get-Event -SourceIdentifier $probeWatchId -ErrorAction SilentlyContinue | Remove-Event
            Get-Event -SourceIdentifier ($probeWatchId + "-changed") -ErrorAction SilentlyContinue | Remove-Event
            $probeLink = if ($probe.Label -eq "Runner path") { Join-Path $probeRepo "runner" } else { Join-Path $probeRepo ".builds/t11-verification" }
            if (Test-Path -LiteralPath $probeLink) { try { [System.IO.Directory]::Delete($probeLink, $false) } catch { $pathRegressionCleanupFailures.Add("$probeLink : $($_.Exception.Message)") } }
            foreach ($ownedPath in @($probeInvoker,$probeScript,$probeHarness,(Join-Path $probeRepo "src/Unit.Tests"),(Join-Path $probeRepo "src"),(Join-Path $probeRepo ".builds"),$probeRepo)) {
                if ($ownedPath -and (Test-Path -LiteralPath $ownedPath)) { try { if ((Get-Item -LiteralPath $ownedPath -Force).PSIsContainer) { [System.IO.Directory]::Delete($ownedPath, $false) } else { [System.IO.File]::Delete($ownedPath) } } catch { $pathRegressionCleanupFailures.Add("$ownedPath : $($_.Exception.Message)") } }
            }
        }
        try {
            $afterEntries = @(Get-ChildItem -LiteralPath $probe.Target -Force | Select-Object -ExpandProperty Name)
            if (Compare-Object $beforeEntries $afterEntries) { $probeTargetChangeFailures.Add("$($probe.Label) junction target changed after rejection: '$($probe.Target)'.") }
        }
        catch { $probeSnapshotFailures.Add("$($probe.Label) target snapshot failed for '$($probe.Target)': $($_.Exception.Message)") }
        if ($probeFailure) {
            $probeCleanupFailures = @($pathRegressionCleanupFailures | Select-Object -Skip $probeCleanupStart)
            $message = $probeFailure
            if ($probeSnapshotFailures.Count) { $message += "`nSnapshot errors: $($probeSnapshotFailures -join '; ')" }
            if ($probeTargetChangeFailures.Count) { $message += "`nTarget-change errors: $($probeTargetChangeFailures -join '; ')" }
            if ($probeCleanupFailures.Count) { $message += "`nCleanup errors: $($probeCleanupFailures -join '; ')" }
            throw $message
        }
        if ($probeSnapshotFailures.Count) { throw ($probeSnapshotFailures -join '; ') }
        if ($probeTargetChangeFailures.Count) { throw ($probeTargetChangeFailures -join '; ') }
    }
    New-Item -ItemType Directory -Path $startupHarness,$buildsTarget -Force | Out-Null
    Copy-Item -LiteralPath $PSCommandPath -Destination $startupScript
    New-Item -ItemType Junction -Path $buildsJunction -Target $buildsTarget | Out-Null
    $watcher = [System.IO.FileSystemWatcher]::new($buildsTarget)
    $watcher.IncludeSubdirectories = $true
    $watcher.NotifyFilter = [IO.NotifyFilters]::FileName -bor [IO.NotifyFilters]::DirectoryName -bor [IO.NotifyFilters]::LastWrite
    $watchId = "t11-builds-watch-" + [guid]::NewGuid().ToString("N")
    Register-ObjectEvent -InputObject $watcher -EventName Created -SourceIdentifier $watchId | Out-Null
    Register-ObjectEvent -InputObject $watcher -EventName Changed -SourceIdentifier ($watchId + "-changed") | Out-Null
    $watcher.EnableRaisingEvents = $true
    $startupInvoker = Join-Path $startupHarness "invoke-startup.ps1"
    @"
try {
    & '$($startupScript.Replace("'", "''"))' -Runner runner -SkipPathRegressionProbes
    exit `$LASTEXITCODE
}
catch {
    [Console]::Out.WriteLine(`$_.Exception.Message)
    exit 1
}
"@ | Set-Content -LiteralPath $startupInvoker
    $buildsProbeFailure = $null
    $buildsSnapshotFailures = [System.Collections.Generic.List[string]]::new()
    $buildsTargetChangeFailures = [System.Collections.Generic.List[string]]::new()
    $buildsCleanupStart = $pathRegressionCleanupFailures.Count
    $buildsBeforeEntries = @(Get-ChildItem -LiteralPath $buildsTarget -Force | Select-Object -ExpandProperty Name)
    try {
        $startupOutput = & pwsh -NoProfile -File $startupInvoker 2>&1
        $startupExit = $LASTEXITCODE
        $startupDiagnostic = ($startupOutput | Out-String -Width 4096).Trim()
        $watchedEvents = @(Get-Event -SourceIdentifier $watchId -ErrorAction SilentlyContinue) + @(Get-Event -SourceIdentifier ($watchId + "-changed") -ErrorAction SilentlyContinue)
        $expectedBuildsDiagnostic = "Scratch parent contains a link or junction at '$buildsJunction'."
        if ($startupExit -eq 0 -or $startupDiagnostic -cne $expectedBuildsDiagnostic) { $buildsProbeFailure = "Copied harness returned an unexpected .builds result. Expected '$expectedBuildsDiagnostic', exit nonzero. Actual exit=$startupExit message='$startupDiagnostic'." }
        elseif ($watchedEvents.Count -gt 0) { $buildsProbeFailure = "Copied harness wrote through .builds junction '$buildsJunction'." }
        else { $pathProbeSummaries.Add([pscustomobject]@{ probe = ".builds-junction-startup"; exitCode = $startupExit; diagnostic = $startupDiagnostic; watcherEvents = $watchedEvents.Count; targetUnchanged = $true }) }
    }
    catch { $buildsProbeFailure = $_.Exception.Message }
    finally {
        if ($watcher) { $watcher.EnableRaisingEvents = $false; $watcher.Dispose(); $watcher = $null }
        Unregister-Event -SourceIdentifier $watchId -ErrorAction SilentlyContinue
        Unregister-Event -SourceIdentifier ($watchId + "-changed") -ErrorAction SilentlyContinue
        Get-Event -SourceIdentifier $watchId -ErrorAction SilentlyContinue | Remove-Event
        Get-Event -SourceIdentifier ($watchId + "-changed") -ErrorAction SilentlyContinue | Remove-Event
        if (Test-Path -LiteralPath $buildsJunction) { try { [System.IO.Directory]::Delete($buildsJunction, $false) } catch { $pathRegressionCleanupFailures.Add("$buildsJunction : $($_.Exception.Message)") } }
        foreach ($ownedPath in @($startupInvoker,$startupScript,$startupHarness,(Join-Path $startupRepo "src/Unit.Tests"),(Join-Path $startupRepo "src"),(Join-Path $startupRepo ".builds"),$startupRepo)) {
            if ($ownedPath -and (Test-Path -LiteralPath $ownedPath)) { try { if ((Get-Item -LiteralPath $ownedPath -Force).PSIsContainer) { [System.IO.Directory]::Delete($ownedPath, $false) } else { [System.IO.File]::Delete($ownedPath) } } catch { $pathRegressionCleanupFailures.Add("$ownedPath : $($_.Exception.Message)") } }
        }
    }
    try {
        $buildsAfterEntries = @(Get-ChildItem -LiteralPath $buildsTarget -Force | Select-Object -ExpandProperty Name)
        if (Compare-Object $buildsBeforeEntries $buildsAfterEntries) { $buildsTargetChangeFailures.Add(".builds junction target changed after rejection: '$buildsTarget'.") }
    }
    catch { $buildsSnapshotFailures.Add(".builds target snapshot failed for '$buildsTarget': $($_.Exception.Message)") }
    if ($buildsProbeFailure) {
        $buildsCleanupFailures = @($pathRegressionCleanupFailures | Select-Object -Skip $buildsCleanupStart)
        $message = $buildsProbeFailure
        if ($buildsSnapshotFailures.Count) { $message += "`nSnapshot errors: $($buildsSnapshotFailures -join '; ')" }
        if ($buildsTargetChangeFailures.Count) { $message += "`nTarget-change errors: $($buildsTargetChangeFailures -join '; ')" }
        if ($buildsCleanupFailures.Count) { $message += "`nCleanup errors: $($buildsCleanupFailures -join '; ')" }
        throw $message
    }
    if ($buildsSnapshotFailures.Count) { throw ($buildsSnapshotFailures -join '; ') }
    if ($buildsTargetChangeFailures.Count) { throw ($buildsTargetChangeFailures -join '; ') }

    $traversalRepo = Join-Path $pathRegressionRoot "traversal-repo"
    $traversalHarness = Join-Path $traversalRepo "src/Unit.Tests/Pixel.Automation.Authoring.T11Harness"
    $traversalRunner = Join-Path $traversalRepo "runner"
    $traversalScratch = Join-Path $traversalRepo ".builds/t11-verification"
    $traversalSource = Join-Path $pathRegressionRoot "sample.dll"
    $traversalSentinel = Join-Path $traversalRepo ".builds/t11-verification/sample.dll"
    $traversalScript = Join-Path $traversalHarness "verify-t11-cli.ps1"
    New-Item -ItemType Directory -Path $traversalHarness,$traversalRunner,$traversalScratch -Force | Out-Null
    Copy-Item -LiteralPath $PSCommandPath -Destination $traversalScript
    @{ defaultEditorReferences = @('../../sample.dll'); defaultCodeReferences = @(); defaultScriptReferences = @() } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $traversalRunner "appsettings.json")
    Set-Content -LiteralPath $traversalSource -Value "escaped source assembly"
    Set-Content -LiteralPath $traversalSentinel -Value "outside destination sentinel"
    $sentinelHashBefore = (Get-FileHash -LiteralPath $traversalSentinel).Hash
    $traversalOutput = & pwsh -NoProfile -File $traversalScript -Runner runner -SkipPathRegressionProbes 2>&1
    $traversalExit = $LASTEXITCODE
    $traversalDiagnostic = ($traversalOutput | Out-String)
    $sentinelHashAfter = (Get-FileHash -LiteralPath $traversalSentinel).Hash
    if ($traversalExit -eq 0 -or $traversalDiagnostic -notmatch [regex]::Escape("Configured runner reference escapes its root: '../../sample.dll'")) { throw "Copied harness did not reject configured traversal during seed staging. Exit=$traversalExit Output=$traversalOutput" }
    if ($sentinelHashBefore -ne $sentinelHashAfter) { throw "Configured traversal changed sentinel '$traversalSentinel'." }
    $pathProbeSummaries.Add([pscustomobject]@{ probe = "configured-reference-traversal-startup"; exitCode = $traversalExit; diagnostic = $traversalDiagnostic.Trim(); sentinelPath = $traversalSentinel; sentinelHashBefore = $sentinelHashBefore; sentinelHashAfter = $sentinelHashAfter; sentinelUnchanged = $true })
}
catch { $pathRegressionFailure = $_ }
finally {
    if ($probeWatch) { $probeWatch.EnableRaisingEvents = $false; $probeWatch.Dispose() }
    if ($probeWatchId) {
        Unregister-Event -SourceIdentifier $probeWatchId -ErrorAction SilentlyContinue
        Unregister-Event -SourceIdentifier ($probeWatchId + "-changed") -ErrorAction SilentlyContinue
        Get-Event -SourceIdentifier $probeWatchId -ErrorAction SilentlyContinue | Remove-Event
        Get-Event -SourceIdentifier ($probeWatchId + "-changed") -ErrorAction SilentlyContinue | Remove-Event
    }
    if ($watcher) { $watcher.EnableRaisingEvents = $false; $watcher.Dispose() }
    if ($watchId) {
        Unregister-Event -SourceIdentifier $watchId -ErrorAction SilentlyContinue
        Unregister-Event -SourceIdentifier ($watchId + "-changed") -ErrorAction SilentlyContinue
        Get-Event -SourceIdentifier $watchId -ErrorAction SilentlyContinue | Remove-Event
        Get-Event -SourceIdentifier ($watchId + "-changed") -ErrorAction SilentlyContinue | Remove-Event
    }
    if ($pathRegressionOwned -and (Test-Path -LiteralPath $pathRegressionRoot)) {
        $ownedRoot = [System.IO.Path]::GetFullPath($pathRegressionRoot)
        foreach ($entry in @($probeLink,$buildsJunction)) {
            if ($entry -and (Test-Path -LiteralPath $entry)) { try { [System.IO.Directory]::Delete($entry, $false) } catch { $pathRegressionCleanupFailures.Add("$entry : $($_.Exception.Message)") } }
        }
        $pending = [System.Collections.Generic.Stack[string]]::new()
        $postOrder = [System.Collections.Generic.Stack[string]]::new()
        $pending.Push($ownedRoot)
        while ($pending.Count -gt 0) {
            $current = $pending.Pop()
            $postOrder.Push($current)
            try {
                $item = Get-Item -LiteralPath $current -Force
                if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -or -not $item.PSIsContainer) { continue }
                foreach ($child in [System.IO.Directory]::EnumerateFileSystemEntries($current)) { $pending.Push($child) }
            } catch { $pathRegressionCleanupFailures.Add("$current : $($_.Exception.Message)") }
        }
        while ($postOrder.Count -gt 0) {
            $current = $postOrder.Pop()
            try {
                $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
                if (-not $item) { continue }
                if ($item.PSIsContainer) { [System.IO.Directory]::Delete($current, $false) }
                else { [System.IO.File]::Delete($current) }
            } catch { $pathRegressionCleanupFailures.Add("$current : $($_.Exception.Message)") }
        }
    }
    if (-not $pathRegressionParentExisted -and (Test-Path -LiteralPath $pathRegressionParent)) {
        try { if (-not (Get-ChildItem -LiteralPath $pathRegressionParent -Force | Select-Object -First 1)) { [System.IO.Directory]::Delete($pathRegressionParent, $false) } }
        catch { $pathRegressionCleanupFailures.Add("$pathRegressionParent : $($_.Exception.Message)") }
    }
}
if ($pathRegressionFailure) { if ($pathRegressionCleanupFailures.Count) { throw "$($pathRegressionFailure.Exception.Message) Cleanup failures: $($pathRegressionCleanupFailures -join '; ')" }; throw $pathRegressionFailure }
if ($pathRegressionCleanupFailures.Count) { throw "Path regression cleanup failed: $($pathRegressionCleanupFailures -join '; ')" }
}
if (-not $SkipPathRegressionProbes) { Write-Output "T11 startup path regression evidence:`n$($pathProbeSummaries | ConvertTo-Json -Depth 5)" }
New-Item -ItemType Directory -Path $scratchParent -Force | Out-Null
$root = Join-Path $scratchParent ("run-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $root | Out-Null
$probeSummaries = [System.Collections.Generic.List[object]]::new()
$ownedPaths = [System.Collections.Generic.List[string]]::new()

function Remove-OwnedScratch([string]$path) {
    $fullPath = [System.IO.Path]::GetFullPath($path)
    $ownedRoot = [System.IO.Path]::GetFullPath($root).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    if (-not $fullPath.StartsWith($ownedRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove scratch outside this harness run: '$fullPath'."
    }
    if (Test-Path -LiteralPath $fullPath) {
        try { Remove-Item -LiteralPath $fullPath -Recurse -Force -ErrorAction Stop }
        catch { throw "Failed to clean scratch '$fullPath': $($_.Exception.Message)" }
    }
    if (Test-Path -LiteralPath $fullPath) { throw "Scratch remains after cleanup: '$fullPath'." }
}

function Get-ContainedRelativePath([string]$rootPath, [string]$relativePath, [string]$label) {
    if ([System.IO.Path]::IsPathRooted($relativePath)) { throw "$label must be a runner-relative path: '$relativePath'." }
    $rootFull = [System.IO.Path]::GetFullPath($rootPath).TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar)
    $candidate = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($rootFull, $relativePath.Replace('/', [System.IO.Path]::DirectorySeparatorChar).Replace('\', [System.IO.Path]::DirectorySeparatorChar)))
    $rootPrefix = $rootFull + [System.IO.Path]::DirectorySeparatorChar
    if (-not $candidate.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) { throw "$label escapes its root: '$relativePath'." }
    $candidate
}

function Assert-NoReparsePoints([string]$rootPath, [string]$candidatePath, [string]$label) {
    $rootFull = [System.IO.Path]::GetFullPath($rootPath).TrimEnd([System.IO.Path]::DirectorySeparatorChar, [System.IO.Path]::AltDirectorySeparatorChar)
    $candidateFull = [System.IO.Path]::GetFullPath($candidatePath)
    $rootPrefix = $rootFull + [System.IO.Path]::DirectorySeparatorChar
    if (-not $candidateFull.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) { throw "$label escapes its root: '$candidateFull'." }
    $relative = [System.IO.Path]::GetRelativePath($rootFull, $candidateFull)
    $cursor = $rootFull
    foreach ($part in $relative.Split([System.IO.Path]::DirectorySeparatorChar, [System.StringSplitOptions]::RemoveEmptyEntries)) {
        $cursor = Join-Path $cursor $part
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { throw "$label traverses a link or junction at '$cursor'." }
        }
    }
}

function Resolve-ConfiguredSeedSource([string]$runnerRootPath, [string]$relativeReference) {
    $sourcePath = Get-ContainedRelativePath $runnerRootPath $relativeReference "Configured runner reference"
    Assert-NoReparsePoints $runnerRootPath $sourcePath "Configured runner reference"
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) { throw "Configured runner reference is missing at '$relativeReference'." }
    $sourcePath
}

function Copy-ValidatedSeedReference([string]$runnerRootPath, [string]$seedRootPath, [string]$relativeReference, [string]$resolvedSource = $null) {
    $sourcePath = if ($resolvedSource) { [System.IO.Path]::GetFullPath($resolvedSource) } else { Resolve-ConfiguredSeedSource $runnerRootPath $relativeReference }
    Assert-NoLinksInPath $runnerRootPath "Runner path"
    Assert-NoLinksInPath $seedRootPath "Seed staging path"
    Assert-NoReparsePoints $runnerRootPath $sourcePath "Resolved seed source"
    $destinationPath = Get-ContainedRelativePath $seedRootPath $relativeReference "Seed staging destination"
    Assert-NoReparsePoints $seedRootPath $destinationPath "Seed staging destination"
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) { throw "Resolved source is missing at '$relativeReference'." }
    New-Item -ItemType Directory -Path (Split-Path $destinationPath -Parent) -Force | Out-Null
    Assert-NoLinksInPath $seedRootPath "Seed staging path"
    Assert-NoReparsePoints $seedRootPath $destinationPath "Seed staging destination"
    Copy-Item -LiteralPath $sourcePath -Destination $destinationPath
}

try {
$generatedOutput = Join-Path $root "generated-output"
$seedRuntime = Join-Path $root "seed-runtime-minimal"
$seedProjectFile = $null
try {
    New-Item -ItemType Directory -Path $seedRuntime | Out-Null
    $disposableApplications = Join-Path $seedRuntime "Applications"
    New-Item -ItemType Directory -Path $disposableApplications | Out-Null
    $settingsPath = Join-Path $runner "appsettings.json"
    Copy-Item -LiteralPath $settingsPath -Destination $seedRuntime
    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    $runnerRoot = [System.IO.Path]::GetFullPath($runner)
    $seedRoot = [System.IO.Path]::GetFullPath($seedRuntime)
    $configuredReferences = @($settings.defaultEditorReferences) + @($settings.defaultCodeReferences) + @($settings.defaultScriptReferences) | Select-Object -Unique
    $referenceCopies = [System.Collections.Generic.List[object]]::new()
    foreach ($reference in $configuredReferences) {
        $sourcePath = Resolve-ConfiguredSeedSource $runnerRoot ([string]$reference)
        $referenceCopies.Add([pscustomobject]@{ RelativePath = ([string]$reference).Replace('\', '/'); Source = $sourcePath })
    }
    $discoveredAssemblyNames = @(
        "Pixel.Automation.IO.Components.dll",
        "Pixel.Automation.Scripting.Components.dll",
        "Pixel.Automation.Web.Playwright.Components.dll",
        "Microsoft.Playwright.dll"
    )
    foreach ($assemblyName in $discoveredAssemblyNames) {
        $matches = @(Get-ChildItem -LiteralPath $runnerRoot -Recurse -File -Filter $assemblyName | Where-Object {
            try { Assert-NoReparsePoints $runnerRoot $_.FullName "Discovered runner assembly"; $true } catch { $false }
        })
        if ($matches.Count -eq 0) { throw "Required discovered runner assembly '$assemblyName' is missing from '$runnerRoot'." }
        $relativeCandidates = @($matches | ForEach-Object { [System.IO.Path]::GetRelativePath($runnerRoot, $_.FullName).Replace('\', '/') } | Sort-Object -Unique)
        if ($relativeCandidates.Count -gt 1) {
            $preferred = @($relativeCandidates | Where-Object { $_ -eq $assemblyName })
            if ($preferred.Count -eq 1) { $relativeCandidates = $preferred }
            else { throw "Discovered runner assembly '$assemblyName' is ambiguous: $($relativeCandidates -join ', ')." }
        }
        $relativePath = $relativeCandidates[0]
        if (-not (@($referenceCopies | Where-Object RelativePath -eq $relativePath).Count)) {
            $referenceCopies.Add([pscustomobject]@{ RelativePath = $relativePath; Source = $matches | Where-Object { [System.IO.Path]::GetRelativePath($runnerRoot, $_.FullName).Replace('\', '/') -eq $relativePath } | Select-Object -First 1 -ExpandProperty FullName })
        }
    }
    # Exercise the path guard before any copy: neither a missing configured assembly nor traversal may create an output.
    $missingReference = "refs/Definitely-Missing-T11.dll"
    $missingRejected = $false
    try { [void](Resolve-ConfiguredSeedSource $runnerRoot $missingReference) }
    catch { if ($_.Exception.Message -notmatch [regex]::Escape($missingReference)) { throw }; $missingRejected = $true }
    if (-not $missingRejected) { throw "Missing configured reference '$missingReference' was not rejected with its path." }
    $escapedReference = "../../sample.dll"
    $traversalRunner = Join-Path $root "traversal-runner/a/b"
    $traversalSeed = Join-Path $root "traversal-seed/a/b"
    New-Item -ItemType Directory -Path $traversalRunner,$traversalSeed -Force | Out-Null
    $traversalSource = Join-Path (Split-Path (Split-Path $traversalRunner -Parent) -Parent) "sample.dll"
    $traversalSentinel = Join-Path (Split-Path (Split-Path $traversalSeed -Parent) -Parent) "sample.dll"
    Set-Content -LiteralPath $traversalSource -Value "source assembly sentinel"
    Set-Content -LiteralPath $traversalSentinel -Value "destination sentinel"
    $fixtureSettingsPath = Join-Path $traversalRunner "appsettings.json"
    @{ defaultEditorReferences = @($escapedReference); defaultCodeReferences = @(); defaultScriptReferences = @() } | ConvertTo-Json | Set-Content -LiteralPath $fixtureSettingsPath
    $fixtureSettings = Get-Content -LiteralPath $fixtureSettingsPath -Raw | ConvertFrom-Json
    $fixtureReferences = @($fixtureSettings.defaultEditorReferences) + @($fixtureSettings.defaultCodeReferences) + @($fixtureSettings.defaultScriptReferences)
    $sentinelHashBefore = (Get-FileHash -LiteralPath $traversalSentinel).Hash
    $escapeDiagnostic = $null
    try {
        foreach ($configuredReference in $fixtureReferences) { Copy-ValidatedSeedReference $traversalRunner $traversalSeed $configuredReference }
    }
    catch { $escapeDiagnostic = $_.Exception.Message }
    if (-not $escapeDiagnostic -or $escapeDiagnostic -notmatch [regex]::Escape($escapedReference) -or $escapeDiagnostic -notmatch "escapes its root") {
        throw "Actual seed staging did not reject '$escapedReference' with the expected containment diagnostic. Actual: $escapeDiagnostic"
    }
    $sentinelHashAfter = (Get-FileHash -LiteralPath $traversalSentinel).Hash
    if ($sentinelHashBefore -ne $sentinelHashAfter) { throw "Traversal staging changed outside sentinel '$traversalSentinel'." }
    foreach ($referenceCopy in $referenceCopies) {
        Copy-ValidatedSeedReference $runnerRoot $seedRoot $referenceCopy.RelativePath $referenceCopy.Source
    }
    $seedProjectFile = & dotnet run --no-restore --project (Join-Path $PSScriptRoot "Pixel.Automation.Authoring.T11Harness.csproj") -- (Join-Path $PSScriptRoot "t11-two-case-spec.json") $generatedOutput $seedRuntime $disposableApplications | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0) { throw "Project exporter seed generation failed with exit $LASTEXITCODE." }
}
finally { Remove-OwnedScratch $seedRuntime }
if (Test-Path -LiteralPath $seedRuntime) { throw "Seed staging directory remains before first probe: '$seedRuntime'." }
$seedProjectFile = $seedProjectFile.Trim()
$project = Split-Path $seedProjectFile -Parent
$project = (Resolve-Path $project).Path
$fixtureId = (Get-ChildItem -LiteralPath (Join-Path $project "1.0.0.0/TestCases") -Directory | Select-Object -First 1).Name
$caseIds = @(Get-ChildItem -LiteralPath (Join-Path $project "1.0.0.0/TestCases/$fixtureId") -Directory | Sort-Object Name | Select-Object -ExpandProperty Name)
if ($caseIds.Count -ne 2) { throw "Generated input must contain exactly two native test cases; found $($caseIds.Count)." }
$CaseId = $caseIds[0]
$secondCaseId = $caseIds[1]
$versionDirectory = Join-Path $project "1.0.0.0"
if (-not (Test-Path -LiteralPath $versionDirectory -PathType Container)) { throw "Generated project has no 1.0.0.0 version directory." }
$referencesFile = Join-Path $versionDirectory "References.ref"
$referencesText = Get-Content -LiteralPath $referencesFile -Raw
$pluginScriptingReference = "Plugins/Pixel.Automation.Scripting.Components/Pixel.Automation.Scripting.Components.dll"
if (-not $referencesText.Contains($pluginScriptingReference) -or $referencesText.Contains('"Pixel.Automation.Scripting.Components.dll"')) {
    throw "Generated References.ref did not preserve the plugin-only assembly path '$pluginScriptingReference'."
}
$projectId = [System.IO.Path]::GetFileName($project)
function Copy-Project([string]$name) {
    $parent = Join-Path $root $name
    New-Item -ItemType Directory -Path $parent | Out-Null
    Copy-Item -LiteralPath $project -Destination $parent -Recurse
    $copyPath = Join-Path $parent $projectId
    $ownedPaths.Add($copyPath)
    $copyPath
}

function Remove-ProjectCopy([string]$path) {
    Remove-OwnedScratch (Split-Path $path -Parent)
}

function Invoke-RunLocal([string]$name, [string]$projectPath, [string]$runnerPath, [string[]]$selection) {
    $workspace = Join-Path $root $name
    $reportPath = Join-Path $workspace "result.json"
    try {
        & dotnet $cli run-local --project $projectPath --version 1.0.0.0 @selection --runner $runnerPath --workspace $workspace --out $reportPath
        $exitCode = $LASTEXITCODE
        $report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        $nativePath = $report.evidencePaths.runnerResults
        if (-not (Test-Path -LiteralPath $nativePath -PathType Leaf)) {
            $consolePath = $report.evidencePaths.runnerConsole
            $stderrPath = $report.evidencePaths.runnerStderr
            $console = if (Test-Path -LiteralPath $consolePath) { Get-Content -LiteralPath $consolePath -Raw } else { "" }
            $stderr = if (Test-Path -LiteralPath $stderrPath) { Get-Content -LiteralPath $stderrPath -Raw } else { "" }
            throw "run-local probe '$name' produced no native result. Outcome=$($report.outcome), diagnostics=$($report.diagnostics -join ' | '), console=$console, stderr=$stderr"
        }
        $nativeRaw = Get-Content -LiteralPath $nativePath -Raw
        $native = $nativeRaw | ConvertFrom-Json
        $logPath = $report.evidencePaths.runnerLog
        $log = if (Test-Path -LiteralPath $logPath) { Get-Content -LiteralPath $logPath -Raw } else { "" }
        $summary = [pscustomobject]@{
            probe = $name
            exitCode = $exitCode
            outcome = $report.outcome
            rowOutcomes = @($report.rows | ForEach-Object { $_.outcome })
            diagnosticCount = @($report.diagnostics).Count
            lifecycleFailureCount = @($native.lifecycleFailures).Count
            reportPath = $reportPath
            nativeResultPath = $nativePath
            runnerLogPath = $logPath
            perProbeScratchCleaned = $true
        }
        $probeSummaries.Add($summary)
        [pscustomobject]@{ ExitCode = $exitCode; Report = $report; Native = $native; NativeRaw = $nativeRaw; Log = $log; Path = $reportPath; ScratchPath = $workspace }
    }
    finally {
        if (Test-Path -LiteralPath $workspace) {
            try { Remove-Item -LiteralPath $workspace -Recurse -Force -ErrorAction Stop }
            catch { throw "Failed to clean probe scratch '$workspace': $($_.Exception.Message)" }
        }
        if (Test-Path -LiteralPath $workspace) { throw "Probe scratch remains after cleanup: '$workspace'." }
    }
}

function Get-TreeSnapshot([string]$path) {
    Get-ChildItem -LiteralPath $path -Force -Recurse | Sort-Object FullName | ForEach-Object {
        if ($_.PSIsContainer) { "D:$($_.FullName)" } else { "F:$($_.FullName):$((Get-FileHash -LiteralPath $_.FullName).Hash)" }
    }
}
$projectSnapshot = Get-TreeSnapshot $project
$runnerSnapshot = Get-TreeSnapshot $runner
$passingResult = Join-Path $root "passing-native-result.json"
$passingRun = Invoke-RunLocal "seed-pass" $project $runner @("--case", $CaseId)
if ($passingRun.ExitCode -ne 0 -or $passingRun.Report.outcome -ne "passed" -or @($passingRun.Report.rows | Where-Object outcome -eq "passed").Count -ne 2) { throw "Seed run was not a real two-row pass. Report: $($passingRun.Path)" }
$passingNative = $passingRun.Native
if (@($passingNative.results | Where-Object Result -eq 1).Count -ne 2) { throw "Seed native JSON did not contain two passing results." }
$passingProject = Copy-Project "display-name-project"
$firstTestMetadata = Join-Path $passingProject "1.0.0.0/TestCases/$fixtureId/$CaseId/$CaseId.test"
$displayMetadata = Get-Content -LiteralPath $firstTestMetadata -Raw | ConvertFrom-Json
$displayMetadata.DisplayName = "Confirm Failed to open test case error"
$displayMetadata | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $firstTestMetadata
$displayNameRun = Invoke-RunLocal "display-name" $passingProject $runner @("--case", $CaseId)
$displayNameNative = $displayNameRun.Native
if ($displayNameRun.ExitCode -ne 0 -or $displayNameRun.Report.outcome -ne "passed" -or $displayNameRun.Report.rows.Count -ne 2 -or $displayNameNative.lifecycleFailures.Count -ne 0) {
    throw "A passing display name was misclassified. Report: $($displayNameRun.Path)"
}
Remove-ProjectCopy $passingProject
$markupProject = Copy-Project "markup-display-name-project"
$secondTestMetadataPath = Join-Path $markupProject "1.0.0.0/TestCases/$fixtureId/$secondCaseId/$secondCaseId.test"
$secondTestMetadata = Get-Content -LiteralPath $secondTestMetadataPath -Raw | ConvertFrom-Json
$secondTestMetadata.DisplayName = "Case two [not-a-color]"
$secondTestMetadata | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $secondTestMetadataPath
$markupRun = Invoke-RunLocal "literal-markup-display-name" $markupProject $runner @("--case", $CaseId)
$markupNative = $markupRun.Native
$markupLog = $markupRun.Log
$markupFixtureClosedAt = $markupLog.IndexOf("Test fixture : $fixtureId was closed", [StringComparison]::Ordinal)
$markupEnvironmentTeardownAt = $markupLog.IndexOf("Environment teardown completed", [StringComparison]::Ordinal)
if ($markupRun.ExitCode -ne 0 -or $markupRun.Report.outcome -ne "passed" -or @($markupRun.Report.rows | Where-Object outcome -eq "passed").Count -ne 2 -or $markupNative.results.Count -ne 2 -or -not $markupRun.Report.fixtureTeardownObserved -or -not $markupRun.Report.completedLifecyclePhases.Contains("environmentTeardown") -or $markupFixtureClosedAt -lt 0 -or $markupEnvironmentTeardownAt -le $markupFixtureClosedAt) {
    throw "Markup-like unselected case display name disrupted execution or cleanup. Report: $($markupRun.Path)"
}
Remove-ProjectCopy $markupProject
$failureProject = Copy-Project "assertion-project"
$testProcess = Get-Content -LiteralPath (Join-Path $failureProject "1.0.0.0/TestCases/$FixtureId/$CaseId/$CaseId.proc") -Raw | ConvertFrom-Json
$actorScript = Join-Path $failureProject ("1.0.0.0/" + $testProcess.Components[0].ScriptFile)
Set-Content -LiteralPath $actorScript 'throw new System.Exception("Assertion failed: T11 row failure");'
try {
    $staleRunner = Join-Path $root "runner-with-stale-results"
    Copy-Item -LiteralPath $runner -Destination $staleRunner -Recurse
    $staleResults = Join-Path $staleRunner "local-results"
    New-Item -ItemType Directory -Path $staleResults | Out-Null
    Set-Content -LiteralPath (Join-Path $staleResults "pixel-runner-results.json") -Value $passingRun.NativeRaw -NoNewline
    $seededRunnerSnapshot = Get-TreeSnapshot $staleRunner
    $failureRun = Invoke-RunLocal "stale-result-failure" $failureProject $staleRunner @("--case", $CaseId)
    if ($failureRun.ExitCode -ne 1 -or $failureRun.Report.outcome -ne "assertionFailure" -or @($failureRun.Report.rows | Where-Object outcome -eq "failed").Count -ne 2) {
        throw "Stale-result assertion probe did not return two failed rows. Report: $($failureRun.Path)"
    }
    $failureNative = $failureRun.Native
    if (@($failureNative.results | Where-Object Result -eq 2).Count -ne 2) { throw "Fresh native JSON did not contain exactly two failures." }
    if (Compare-Object $runnerSnapshot (Get-TreeSnapshot $runner)) { throw "Seeded source runner tree changed." }
    if (Compare-Object $seededRunnerSnapshot (Get-TreeSnapshot $staleRunner)) { throw "Seeded runner tree changed while running the CLI." }
}
finally {
    if ($staleRunner -and (Test-Path -LiteralPath $staleRunner)) { Remove-OwnedScratch $staleRunner }
}
if (Test-Path -LiteralPath $staleRunner) { throw "Stale-result runner remains before the next probe: '$staleRunner'." }
Remove-ProjectCopy $failureProject

$rowSetupProject = Copy-Project "row-setup-project"
$rowSetupScript = Join-Path $rowSetupProject "1.0.0.0/TestCases/$fixtureId/$CaseId/$CaseId.csx"
Set-Content -LiteralPath $rowSetupScript 'bool observed = false; if (!DeleteFile) throw new System.Exception("T11 row setup failure");'
$rowSetupRun = Invoke-RunLocal "row-setup-failure" $rowSetupProject $runner @("--case", $CaseId)
$rowSetupNative = $rowSetupRun.Native
if ($rowSetupRun.ExitCode -ne 1 -or $rowSetupRun.Report.outcome -ne "setupFailure" -or $rowSetupRun.Report.rows.Count -ne 2 -or $rowSetupRun.Report.rows[0].outcome -ne "passed" -or $rowSetupRun.Report.rows[1].outcome -ne "failed" -or @($rowSetupNative.lifecycleFailures | Where-Object { $_.Phase -eq "testSetup" -and -not $_.AbortsRun }).Count -ne 1 -or $rowSetupNative.executionAborted) {
    throw "Ordinary per-row setup failure was not retained as a non-aborting setup failure. Report: $($rowSetupRun.Path)"
}
Remove-ProjectCopy $rowSetupProject

foreach ($target in @("project", "runner")) {
    $protected = if ($target -eq "project") { $project } else { $runner }
    $extended = "\\?\" + $protected
    $workspace = Join-Path $protected "t11-overlap-probe"
    $report = Join-Path $workspace "reports/result.json"
    $before = Get-TreeSnapshot $protected
    $projectArg = if ($target -eq "project") { $extended } else { $project }
    $runnerArg = if ($target -eq "runner") { $extended } else { $runner }
    $probeOutput = & dotnet $cli run-local --project $projectArg --version 1.0.0.0 --case $CaseId --runner $runnerArg --workspace $workspace --out $report 2>&1
    $probeExit = $LASTEXITCODE
    $diagnostic = ($probeOutput | Out-String).Trim() | ConvertFrom-Json
    if ($probeExit -ne 2 -or $diagnostic.Code -ne "RUN_WORKSPACE_INVALID" -or (Test-Path $workspace)) { throw "$target overlap did not return RUN_WORKSPACE_INVALID before writes. Output: $probeOutput" }
    $after = Get-TreeSnapshot $protected
    if (Compare-Object $before $after) { throw "$target tree changed during overlap rejection." }
}

$fatalRunner = Join-Path $root "runner-fatal"
Copy-Item -LiteralPath $runner -Destination $fatalRunner -Recurse
$fatalSettingsPath = Join-Path $fatalRunner "appsettings.json"
$fatalSettings = Get-Content -LiteralPath $fatalSettingsPath -Raw | ConvertFrom-Json -AsHashtable
$fatalSettings.Serilog.MinimumLevel = "Fatal"
$fatalSettings | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $fatalSettingsPath

$fixtureFailureProject = Copy-Project "bad-fixture-project"
$fixtureProc = Join-Path $fixtureFailureProject "1.0.0.0/TestCases/$FixtureId/$FixtureId.proc"
Set-Content -LiteralPath $fixtureProc '{ malformed fixture'
$fixtureRun = Invoke-RunLocal "fatal-fixture-proc" $fixtureFailureProject $fatalRunner @("--fixture", $FixtureId)
$fixtureNative = $fixtureRun.Native
if ($fixtureRun.ExitCode -ne 1 -or $fixtureRun.Report.outcome -ne "runnerFailure" -or $fixtureRun.Report.skippedCaseIds.Count -ne 0 -or -not ($fixtureRun.Report.diagnostics -match "Invalid character after parsing property name") -or @($fixtureNative.lifecycleFailures | Where-Object { $_.Exception -eq "Newtonsoft.Json.JsonReaderException" -and $_.Message -match "Invalid character" -and $_.FixtureId -eq $FixtureId -and $null -eq $_.CaseId }).Count -ne 1 -or @($fixtureRun.Report.lifecycleFailures | Where-Object { $_.exception -eq "Newtonsoft.Json.JsonReaderException" -and $_.message -match "Invalid character" -and $_.fixtureId -eq $FixtureId -and $null -eq $_.caseId }).Count -ne 1) {
    throw "Malformed fixture process probe failed. Report: $($fixtureRun.Path)"
}
$normalFixtureRun = Invoke-RunLocal "normal-fixture-proc" $fixtureFailureProject $runner @("--fixture", $FixtureId)
$normalFixtureNative = $normalFixtureRun.Native
$normalFixtureLog = $normalFixtureRun.Log
$normalFixtureSetupAt = $normalFixtureLog.IndexOf("Environment setup completed", [StringComparison]::Ordinal)
$normalFixtureTeardownAt = $normalFixtureLog.IndexOf("Environment teardown completed", [StringComparison]::Ordinal)
if ($normalFixtureRun.ExitCode -ne 1 -or $normalFixtureRun.Report.outcome -ne "runnerFailure" -or $normalFixtureRun.Report.rows.Count -ne 0 -or -not $normalFixtureRun.Report.completedLifecyclePhases.Contains("environmentSetup") -or -not $normalFixtureRun.Report.completedLifecyclePhases.Contains("environmentTeardown") -or $normalFixtureSetupAt -lt 0 -or $normalFixtureTeardownAt -le $normalFixtureSetupAt) {
    throw "Normal logging malformed fixture did not complete environment teardown after setup. Report: $($normalFixtureRun.Path)"
}
Remove-ProjectCopy $fixtureFailureProject

$caseFailureProject = Copy-Project "bad-case-project"
$secondCaseId = (Get-ChildItem -LiteralPath (Join-Path $project "1.0.0.0/TestCases/$FixtureId") -Directory | Where-Object Name -ne $CaseId | Select-Object -First 1).Name
$caseProc = Join-Path $caseFailureProject "1.0.0.0/TestCases/$FixtureId/$secondCaseId/$secondCaseId.proc"
Set-Content -LiteralPath $caseProc '{ malformed case'
$caseRun = Invoke-RunLocal "fatal-case-proc" $caseFailureProject $fatalRunner @("--fixture", $FixtureId)
$caseNative = $caseRun.Native
if ($caseRun.ExitCode -ne 1 -or $caseRun.Report.outcome -ne "runnerFailure" -or $caseRun.Report.rows.Count -ne 2 -or $caseRun.Report.abortedCaseIds.Count -ne 1 -or $caseRun.Report.diagnostics.Count -ne 1 -or @($caseNative.lifecycleFailures | Where-Object { $_.CaseId -eq $secondCaseId -and $_.Message -match "Invalid character" }).Count -ne 1) {
    throw "Malformed case process probe failed. Report: $($caseRun.Path)"
}
$normalCaseRun = Invoke-RunLocal "normal-case-proc" $caseFailureProject $runner @("--fixture", $FixtureId)
$normalCaseNative = $normalCaseRun.Native
if ($normalCaseRun.ExitCode -ne 1 -or $normalCaseRun.Report.outcome -ne "runnerFailure" -or @($normalCaseRun.Report.rows | Where-Object outcome -eq "passed").Count -ne 2 -or @($normalCaseRun.Report.diagnostics | Where-Object { $_ -match "Invalid character after parsing property name" }).Count -ne 1 -or @($normalCaseNative.lifecycleFailures | Where-Object { $_.CaseId -eq $secondCaseId -and $_.Message -match "Invalid character" }).Count -ne 1 -or -not $normalCaseRun.Report.completedLifecyclePhases.Contains("fixtureTeardown") -or -not $normalCaseRun.Report.completedLifecyclePhases.Contains("environmentTeardown")) {
    throw "Normal logging parse failure did not preserve one diagnostic and complete both teardown phases. Report: $($normalCaseRun.Path)"
}
$normalCaseLog = $normalCaseRun.Log
$normalCaseFixtureClosedAt = $normalCaseLog.IndexOf("Test fixture : $fixtureId was closed", [StringComparison]::Ordinal)
$normalCaseEnvironmentTeardownAt = $normalCaseLog.IndexOf("Environment teardown completed", [StringComparison]::Ordinal)
if ($normalCaseFixtureClosedAt -lt 0 -or $normalCaseEnvironmentTeardownAt -le $normalCaseFixtureClosedAt) { throw "Malformed case process did not close its fixture before environment teardown. Report: $($normalCaseRun.Path)" }
Remove-ProjectCopy $caseFailureProject
$teardownFailureProject = Copy-Project "parse-and-teardown-failure-project"
$teardownFixtureScript = Join-Path $teardownFailureProject "1.0.0.0/TestCases/$FixtureId/$FixtureId.csx"
Set-Content -LiteralPath $teardownFixtureScript 'System.IO.File.WriteAllText(System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-teardown-count.marker"), (System.IO.File.Exists(System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-teardown-count.marker")) ? int.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-teardown-count.marker"))) + 1 : 1).ToString()); if (int.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-teardown-count.marker"))) >= 6) throw new System.InvalidOperationException("T11 separate fixture teardown failure");'
$teardownProc = Join-Path $teardownFailureProject "1.0.0.0/TestCases/$FixtureId/$secondCaseId/$secondCaseId.proc"
Set-Content -LiteralPath $teardownProc '{ malformed case'
$teardownRun = Invoke-RunLocal "parse-and-teardown-failure" $teardownFailureProject $runner @("--fixture", $FixtureId)
$teardownNative = $teardownRun.Native
$teardownExpectedCaseId = $secondCaseId
foreach ($result in @(@($teardownNative.lifecycleFailures), @($teardownRun.Report.lifecycleFailures))) {
    $parseFailures = @($result | Where-Object { $_.Message -match "Invalid character" -and $_.CaseId -eq $teardownExpectedCaseId })
    $cleanupFailures = @($result | Where-Object { $_.Message -match "T11 separate fixture teardown failure" })
    if ($parseFailures.Count -ne 1 -or $cleanupFailures.Count -ne 1) { throw "Distinct parse and teardown failures were not carried in both JSON artifacts." }
}
if ($teardownRun.ExitCode -ne 1 -or $teardownRun.Report.outcome -ne "runnerFailure" -or @($teardownRun.Report.rows | Where-Object outcome -eq "passed").Count -ne 2) { throw "Parse plus teardown probe did not retain the two earlier passing rows. Report: $($teardownRun.Path)" }
Remove-ProjectCopy $teardownFailureProject

$firstInitProject = Copy-Project "first-init-project"
$firstInitScript = Join-Path $firstInitProject "1.0.0.0/TestCases/$FixtureId/$FixtureId.csx"
Set-Content -LiteralPath $firstInitScript 'if (!System.IO.File.Exists(System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-open-once.marker"))) { System.IO.File.WriteAllText(System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-open-once.marker"), "seen"); throw new System.InvalidOperationException("T11 fixture initializer failed once"); }'
foreach ($logging in @(@{ Name = "normal"; Runtime = $runner }, @{ Name = "fatal"; Runtime = $fatalRunner })) {
    $initRun = Invoke-RunLocal "$($logging.Name)-fixture-initializer-failure" $firstInitProject $logging.Runtime @("--fixture", $FixtureId)
    $initNative = $initRun.Native
    $nativeFailure = @($initNative.lifecycleFailures | Where-Object { $_.Phase -eq "fixtureSetup" -and $_.Message -match "T11 fixture initializer failed once" -and $_.StackTrace -match "TryOpenTestFixture" })
    $reportFailure = @($initRun.Report.lifecycleFailures | Where-Object { $_.Phase -eq "fixtureSetup" -and $_.Message -match "T11 fixture initializer failed once" -and $_.StackTrace -match "TryOpenTestFixture" })
    if ($initRun.ExitCode -ne 1 -or $initRun.Report.outcome -ne "setupFailure" -or $initRun.Report.rows.Count -ne 0 -or $nativeFailure.Count -ne 1 -or $reportFailure.Count -ne 1) { throw "$($logging.Name) fixture initializer failure was not reported as setupFailure. Report: $($initRun.Path)" }
    if ($logging.Name -eq "normal") {
        $initLog = $initRun.Log
        $closedAt = $initLog.IndexOf("Test fixture : $fixtureId was closed", [StringComparison]::Ordinal)
        $environmentAt = $initLog.IndexOf("Environment teardown completed", [StringComparison]::Ordinal)
        if ($closedAt -lt 0 -or $environmentAt -le $closedAt) { throw "Fixture failure did not close before environment teardown." }
    }
}
Remove-ProjectCopy $firstInitProject

$secondInitProject = Copy-Project "second-init-project"
$secondInitScript = Join-Path $secondInitProject "1.0.0.0/TestCases/$FixtureId/$secondCaseId/$secondCaseId.csx"
Set-Content -LiteralPath $secondInitScript 'throw new System.Exception("T11 second case initializer failure");'
$secondInitRun = Invoke-RunLocal "fatal-second-case-init" $secondInitProject $fatalRunner @("--fixture", $FixtureId)
$secondInitNative = $secondInitRun.Native
if ($secondInitRun.ExitCode -ne 1 -or $secondInitRun.Report.outcome -ne "runnerFailure" -or $secondInitRun.Report.rows.Count -ne 2 -or @($secondInitRun.Report.rows | Where-Object outcome -eq "passed").Count -ne 2 -or $secondInitRun.Report.abortedCaseIds[0] -ne $secondCaseId -or -not ($secondInitRun.Report.diagnostics -match "T11 second case initializer failure") -or @($secondInitNative.lifecycleFailures | Where-Object { $_.CaseId -eq $secondCaseId -and $_.Message -match "T11 second case initializer failure" -and $_.StackTrace -match "TryOpenTestCase" }).Count -ne 1) {
    throw "Second case initialization abort probe failed. Report: $($secondInitRun.Path)"
}
Remove-ProjectCopy $secondInitProject

$firstCaseInitProject = Copy-Project "first-case-init-project"
$firstCaseInitScript = Join-Path $firstCaseInitProject "1.0.0.0/TestCases/$FixtureId/$CaseId/$CaseId.csx"
Set-Content -LiteralPath $firstCaseInitScript 'throw new System.Exception("T11 first case initializer failure");'
try {
    $firstCaseInitRun = Invoke-RunLocal "fatal-first-case-init" $firstCaseInitProject $fatalRunner @("--fixture", $FixtureId)
    $firstCaseInitNative = $firstCaseInitRun.Native
    if ($firstCaseInitRun.ExitCode -ne 1 -or $firstCaseInitRun.Report.outcome -ne "runnerFailure" -or $firstCaseInitRun.Report.rows.Count -ne 0 -or $firstCaseInitRun.Report.abortedCaseIds.Count -ne 1 -or $firstCaseInitRun.Report.abortedCaseIds[0] -ne $CaseId -or @($firstCaseInitNative.lifecycleFailures | Where-Object { $_.CaseId -eq $CaseId -and $_.Message -match "T11 first case initializer failure" -and $_.StackTrace -match "TryOpenTestCase" }).Count -ne 1) {
        throw "First case initialization abort did not stop the later case. Report: $($firstCaseInitRun.Path)"
    }
}
finally {
    Remove-OwnedScratch $fatalRunner
    Remove-ProjectCopy $firstCaseInitProject
}
if (Test-Path -LiteralPath $fatalRunner) { throw "Fatal runner remains before the final regular-runner probe: '$fatalRunner'." }

$setupThenAbortProject = Copy-Project "non-aborting-fixture-setup-then-case-abort-project"
$setupThenAbortFixtureScript = Join-Path $setupThenAbortProject "1.0.0.0/TestCases/$FixtureId/$FixtureId.csx"
Set-Content -LiteralPath $setupThenAbortFixtureScript @'
var invocationPath = System.IO.Path.Combine(System.Environment.CurrentDirectory, "fixture-setup-invocations.marker");
var invocation = System.IO.File.Exists(invocationPath) ? int.Parse(System.IO.File.ReadAllText(invocationPath)) + 1 : 1;
System.IO.File.WriteAllText(invocationPath, invocation.ToString());
if (invocation == 2) throw new System.InvalidOperationException("T11 non-aborting one-time fixture setup failure");
'@
$setupThenAbortCaseScript = Join-Path $setupThenAbortProject "1.0.0.0/TestCases/$FixtureId/$CaseId/$CaseId.csx"
Set-Content -LiteralPath $setupThenAbortCaseScript 'throw new System.Exception("T11 case abort after fixture setup failure");'
$setupThenAbortRun = Invoke-RunLocal "fixture-setup-then-case-abort" $setupThenAbortProject $runner @("--fixture", $FixtureId)
$setupThenAbortNative = $setupThenAbortRun.Native
$nonAbortingSetup = @($setupThenAbortNative.lifecycleFailures | Where-Object { $_.Phase -eq "fixtureSetup" -and -not $_.AbortsRun -and $_.Message -match "T11 non-aborting one-time fixture setup failure" })
if ($setupThenAbortRun.ExitCode -ne 1 -or $setupThenAbortRun.Report.outcome -ne "runnerFailure" -or $setupThenAbortRun.Report.abortedCaseIds.Count -ne 1 -or $setupThenAbortRun.Report.abortedCaseIds[0] -ne $CaseId -or $nonAbortingSetup.Count -ne 1 -or @($setupThenAbortNative.lifecycleFailures | Where-Object { $_.CaseId -eq $CaseId -and $_.Message -match "T11 case abort after fixture setup failure" }).Count -ne 1) {
    throw "A non-aborting fixture setup failure incorrectly classified a later case abort. Report: $($setupThenAbortRun.Path)"
}
Remove-ProjectCopy $setupThenAbortProject

if (Compare-Object $projectSnapshot (Get-TreeSnapshot $project)) { throw "Generated source project tree changed." }
Write-Output ("T11 probe summaries (evidence paths are under per-probe scratch removed immediately after capture):`n" + ($probeSummaries | ConvertTo-Json -Depth 8))
Write-Output "Harness scratch: $root (scheduled for deletion on exit)."
}
finally {
    $scratchRoot = [System.IO.Path]::GetFullPath($root)
    $expectedParent = [System.IO.Path]::GetFullPath($scratchParent).TrimEnd([System.IO.Path]::DirectorySeparatorChar) + [System.IO.Path]::DirectorySeparatorChar
    if (-not $scratchRoot.StartsWith($expectedParent, [System.StringComparison]::OrdinalIgnoreCase) -or -not (Split-Path $scratchRoot -Leaf).StartsWith("run-", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean unexpected harness path '$scratchRoot'."
    }
    if (Test-Path -LiteralPath $scratchRoot) {
        try { Remove-Item -LiteralPath $scratchRoot -Recurse -Force -ErrorAction Stop }
        catch { throw "Failed to clean harness scratch '$scratchRoot': $($_.Exception.Message)" }
    }
    if (Test-Path -LiteralPath $scratchRoot) { throw "Harness scratch remains after cleanup: '$scratchRoot'." }
    if (-not $scratchParentExisted -and (Test-Path -LiteralPath $scratchParent -PathType Container) -and -not (Get-ChildItem -LiteralPath $scratchParent -Force | Select-Object -First 1)) {
        try { Remove-Item -LiteralPath $scratchParent -Force -ErrorAction Stop }
        catch { throw "Failed to remove empty harness scratch parent '$scratchParent': $($_.Exception.Message)" }
    }
    Write-Output "T11 harness cleanup verified: '$scratchRoot' removed; no per-probe workspaces remain."
}
