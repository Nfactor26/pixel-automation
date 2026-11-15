param([switch]$KeepArtifacts)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
function Invoke-Cli([string[]]$Arguments, [int]$ExpectedExit) {
    $lines = & dotnet $script:cli @Arguments 2>&1
    $actual = $LASTEXITCODE
    if ($actual -ne $ExpectedExit) { throw "dotnet $($Arguments -join ' ') exited $actual; expected $ExpectedExit. Output: $($lines -join ' ')" }
}
function Get-TreeHash([string]$Directory) {
    $entries = Get-ChildItem $Directory -Recurse -File | ForEach-Object {
        '{0}:{1}' -f [IO.Path]::GetRelativePath($Directory, $_.FullName), (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    } | Sort-Object
    $bytes = [Text.Encoding]::UTF8.GetBytes(($entries -join "`n"))
    $stream = [IO.MemoryStream]::new($bytes)
    try { return (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
}
function Get-GeneratedScriptPath([string]$Namespace, [string]$Name, [string]$FixtureId, [string]$CaseId, [string]$ScopedKey, [string]$Code) {
    $contentHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Code)))
    $contentKey = "$ScopedKey/$contentHash"
    $identityHash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("$Namespace/$Name/$contentKey"))
    $stableId = [guid]::new([byte[]]$identityHash[0..15]).ToString()
    return "1.0.0.0/TestCases/$FixtureId/$CaseId/$stableId.csx"
}
function Get-StableId([string]$Namespace, [string]$Name, [string]$Key) {
    $hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("$Namespace/$Name/$Key"))
    return [guid]::new([byte[]]$hash[0..15]).ToString()
}
function Find-NativeNode($Node, [string]$Id) {
    if ($null -eq $Node) { return $null }
    if ($Node -is [System.Collections.IDictionary]) {
        if ($Node.Id -eq $Id) { return ,$Node }
        foreach ($value in $Node.Values) { $found = Find-NativeNode $value $Id; if ($found) { return ,$found } }
    } elseif ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) {
        foreach ($value in $Node) { $found = Find-NativeNode $value $Id; if ($found) { return $found } }
    } elseif ($Node -is [pscustomobject]) {
        if ($Node.Id -eq $Id) { return ,$Node }
        foreach ($property in $Node.PSObject.Properties) { $found = Find-NativeNode $property.Value $Id; if ($found) { return ,$found } }
    }
    return $null
}
function Get-UniqueMatch($Items, [scriptblock]$Predicate, [string]$Description) {
    $matches = @($Items | Where-Object $Predicate)
    if ($matches.Count -ne 1) { throw "Expected exactly one $Description; found $($matches.Count)." }
    return $matches[0]
}
function ConvertFrom-JsonPreservingNumbers([System.Text.Json.JsonElement]$Element, [string]$PropertyName = '') {
    if ([string]$Element.ValueKind -eq '' -or $Element.ValueKind -eq [System.Text.Json.JsonValueKind]::Undefined) { return $null }
    if ($PropertyName -ceq 'value') { return $Element.Clone() }
    switch ($Element.ValueKind) {
        'Object' {
            $properties = [ordered]@{}
            foreach ($property in $Element.EnumerateObject()) { $properties[$property.Name] = ConvertFrom-JsonPreservingNumbers $property.Value $property.Name }
            return [pscustomobject]$properties
        }
        'Array' {
            $items = [Collections.Generic.List[object]]::new()
            foreach ($item in $Element.EnumerateArray()) { $items.Add((ConvertFrom-JsonPreservingNumbers $item)) }
            return ,$items.ToArray()
        }
        'String' { return $Element.GetString() }
        'Number' { return $Element.Clone() }
        'True' { return $true }
        'False' { return $false }
        'Null' { return $null }
        'Undefined' { return $null }
        default { throw "Unsupported JSON value kind '$($Element.ValueKind)' while reading authoring input." }
    }
}
function Read-AuthoringJson([string]$JsonText) {
    $document = [System.Text.Json.JsonDocument]::Parse($JsonText)
    try { return ConvertFrom-JsonPreservingNumbers $document.RootElement } finally { $document.Dispose() }
}
function Get-ArgumentField($Definition, [string]$Field) {
    $property = if ($null -ne $Definition) { $Definition.PSObject.Properties[$Field] } else { $null }
    if ($null -ne $property) { return [pscustomobject]@{ Present = $true; Value = $property.Value } }
    $default = switch ($Field) {
        'mode' { 'literal' }
        'scope' { 'auto' }
        'imports' { ,@() }
        default { $null }
    }
    return [pscustomobject]@{ Present = $false; Value = $default }
}
function Convert-ArgumentFieldForComparison($Definition, [string]$Field) {
    $fieldValue = Get-ArgumentField $Definition $Field
    $json = if ($fieldValue.Value -is [System.Text.Json.JsonElement]) { $fieldValue.Value.GetRawText() }
        else { ConvertTo-Json -InputObject $fieldValue.Value -Compress -Depth 50 }
    return [pscustomobject]@{ Present = $fieldValue.Present; Json = [string]$json; Value = $fieldValue.Value }
}
function Get-UpdateScriptAllowlist($UpdateSpec, $BaselineSpec, [string]$ProjectRoot, [string]$CaseProc, [string]$SelectedFixtureId, [string]$SelectedCaseId) {
    $allowed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $baselineFixture = Get-UniqueMatch $BaselineSpec.fixtures { (Get-StableId $BaselineSpec.namespace $BaselineSpec.name "fixture/$($_.key)") -ceq $SelectedFixtureId } "compiled fixture ID '$SelectedFixtureId'"
    $baselineTest = Get-UniqueMatch $baselineFixture.tests { (Get-StableId $BaselineSpec.namespace $BaselineSpec.name "test/$($_.key)") -ceq $SelectedCaseId } "compiled case ID '$SelectedCaseId'"
    $updateFixture = Get-UniqueMatch $UpdateSpec.fixtures { $_.key -ceq $baselineFixture.key } "update fixture '$($baselineFixture.key)'"
    $updateTest = Get-UniqueMatch $updateFixture.tests { $_.key -ceq $baselineTest.key } "update case '$($baselineTest.key)'"
    $baselineSteps = @(Get-KeyedNodes $baselineTest)
    $updateSteps = @(Get-UpdateSteps @($updateTest.steps))
    foreach ($step in $updateSteps) {
        foreach ($scriptArgument in $step.arguments.PSObject.Properties | Where-Object { $_.Value.mode -eq 'script' }) {
            $baselineStep = Get-UniqueMatch $baselineSteps { $_.key -ceq $step.key } "baseline step '$($step.key)' in case '$($updateTest.key)'"
            $baselineArgumentProperty = @($baselineStep.arguments.PSObject.Properties | Where-Object Name -CEQ $scriptArgument.Name)
            if ($baselineArgumentProperty.Count -ne 1) { throw "Expected exactly one baseline argument '$($step.key).$($scriptArgument.Name)'; found $($baselineArgumentProperty.Count)." }
            $baselineDefinition = $baselineArgumentProperty[0].Value
            foreach ($field in 'type','mode','value','binding','scope','templateBody','imports') {
                $before = Convert-ArgumentFieldForComparison $baselineDefinition $field
                $after = Convert-ArgumentFieldForComparison $scriptArgument.Value $field
                # Compare effective model values. Only `value` uses presence as part of its
                # meaning: omitted means no literal, while explicit JSON null is a value.
                if ($field -eq 'value') {
                    $equal = $before.Present -eq $after.Present
                    if ($equal -and $before.Present) {
                        $equal = [System.Text.Json.JsonElement]::DeepEquals($before.Value, $after.Value)
                    }
                } else {
                    $equal = [string]::Equals($before.Json, $after.Json, [StringComparison]::Ordinal)
                }
                if (-not $equal) {
                    throw "Scripted argument '$($step.key).$($scriptArgument.Name)' field '$field' differs from its unique baseline definition."
                }
            }
        }
    }
    # Resolve the exact matching definitions before opening any native script bytes.
    $nativeCase = Get-Content -LiteralPath $CaseProc -Raw | ConvertFrom-Json -DateKind String -AsHashtable
    foreach ($fixture in $UpdateSpec.fixtures) {
        foreach ($test in $fixture.tests) {
            $testId = Get-StableId $UpdateSpec.namespace $UpdateSpec.name "test/$($test.key)"
            foreach ($step in @(Get-UpdateSteps @($test.steps))) {
                foreach ($script in $step.scripts.PSObject.Properties) {
                    [void]$allowed.Add((Get-GeneratedScriptPath $UpdateSpec.namespace $UpdateSpec.name $SelectedFixtureId $SelectedCaseId "$testId/$($step.key)/$($script.Name)" ([string]$script.Value)))
                }
                $stepId = Get-StableId $UpdateSpec.namespace $UpdateSpec.name "step/$testId/$($step.key)"
                $nativeNode = Find-NativeNode $nativeCase $stepId
                if (-not $nativeNode) {
                    $stepId = Get-StableId $UpdateSpec.namespace $UpdateSpec.name "step-actor/$testId/$($step.key)"
                    $nativeNode = Find-NativeNode $nativeCase $stepId
                }
                foreach ($argument in $step.arguments.PSObject.Properties) {
                    if ($argument.Value.mode -ne 'script') { continue }
                    $scriptFile = if ($nativeNode) { $nativeNode[$argument.Name].ScriptFile } else { $null }
                    if (-not $scriptFile) { $nativeKeys = if ($nativeNode -is [System.Collections.IDictionary]) { $nativeNode.Keys -join ',' } else { 'no native node' }; throw "Cannot independently verify generated dependency for '$($step.key).$($argument.Name)': selected native case has no script reference (stepId=$stepId; nativeKeys=$nativeKeys)." }
                    $codePath = Join-Path (Join-Path $ProjectRoot '1.0.0.0') $scriptFile
                    if (-not (Test-Path -LiteralPath $codePath -PathType Leaf)) { throw "Selected native case script dependency is missing: $codePath" }
                    $code = Get-Content -LiteralPath $codePath -Raw
                    $baselineArgument = $nativeNode[$argument.Name]
                    if (-not $baselineArgument -or $baselineArgument.Mode -ne 4 -or -not $baselineArgument.ScriptFile -or
                        $baselineArgument.ScriptFile -ne $scriptFile -or [string]::IsNullOrWhiteSpace([string]$argument.Value.templateBody)) {
                        throw "Cannot verify the complete scripted argument definition for '$($step.key).$($argument.Name)' against the selected native case."
                    }
                    [void]$allowed.Add((Get-GeneratedScriptPath $UpdateSpec.namespace $UpdateSpec.name $SelectedFixtureId $SelectedCaseId "$testId/$($step.key)/argument/$($argument.Name)" $code))
                }
            }
        }
    }
    return ,$allowed
}
function Get-UpdateSteps($Steps) {
    foreach ($step in $Steps) {
        $step
        foreach ($slot in $step.slots.PSObject.Properties) { Get-UpdateSteps @($slot.Value) }
    }
}
function Get-KeyedNodes($Node) {
    if ($null -eq $Node) { return }
    if ($Node -is [System.Collections.IEnumerable] -and $Node -isnot [string]) { foreach ($item in $Node) { Get-KeyedNodes $item }; return }
    if ($Node -is [pscustomobject]) {
        if ($Node.key -and $Node.arguments) { $Node }
        foreach ($property in $Node.PSObject.Properties) { Get-KeyedNodes $property.Value }
    }
}
function Assert-UpdateScope($Changes, [string]$CaseRoot, [string[]]$CaseFiles, [Collections.Generic.HashSet[string]]$GeneratedScripts, [string[]]$Metadata) {
    foreach ($change in $Changes) {
        $path = ([string]$change.path).Replace('\','/')
        if ($path -notin $CaseFiles -and -not $GeneratedScripts.Contains($path) -and $path -notin $Metadata) { throw "Update plan contains a path outside the independent case scope: $path" }
        if ($change.operation -notin @('add', 'update')) { throw "Update plan has unsupported operation '$($change.operation)' for '$path'." }
    }
}
function Assert-RowTeardown([string[]]$Lines) {
    if ($Lines.Count -ne 3) { throw "Expected three per-row teardown records, found $($Lines.Count)." }
    foreach ($email in 'alpha@pixel.invalid', 'beta@pixel.invalid', 'gamma@pixel.invalid') {
        if (@($Lines | Where-Object { $_ -eq $email }).Count -ne 1) { throw "Teardown evidence must contain '$email' exactly once." }
    }
}
function Assert-ScenarioMapping($Mappings, [string]$FixtureId, [string]$CaseId) {
    $matches = @($Mappings | Where-Object { $_.scenarioStepKey -eq 'enter-email' -and $_.scenarioCheckKeys -contains 'email-domain' -and $_.fixtureId -eq $FixtureId -and $_.caseId -eq $CaseId })
    if ($matches.Count -ne 3) { throw "Expected three row failure mappings for enter-email/email-domain, found $($matches.Count)." }
}
function Test-ResolvedCapture($Resolution, [string]$ApplicationId, [string]$ScreenId) {
    $steps = @($Resolution.steps | Where-Object instructionId -eq 'open-registration')
    return $Resolution.status -eq 'resolved' -and -not $Resolution.clarificationRequired -and $steps.Count -eq 1 -and
        $steps[0].status -eq 'matched' -and $steps[0].candidates.Count -eq 1 -and
        $steps[0].candidates[0].applicationId -eq $ApplicationId -and
        $steps[0].candidates[0].id -eq '036d00d9-74a2-4a9c-8a56-4ebc1c000a05' -and
        $steps[0].candidates[0].version -eq '1.0' -and $steps[0].candidates[0].screenId -eq $ScreenId
}
Push-Location $repo
$rootCreated = $false
$base = $null
$server = $null
$captureOriginal = $null
$captureHidden = $null
    $modeFile = $null
try {
    $cli = (Resolve-Path 'src/Pixel.Automation.Authoring.Cli/bin/Debug/net10.0-windows/Pixel.Automation.Authoring.Cli.dll').Path
    $designer = (Resolve-Path '.builds/Debug/Designer/net10.0-windows').Path
    $runner = (Resolve-Path '.builds/Debug/Runner/net10.0-windows').Path
    $appId = '6f039b87-ec93-44c6-bfdf-78c0e7a1b20b'
    $base = Join-Path (Join-Path $repo '.builds/t13-verification') ('quickstart-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $base | Out-Null
    $rootCreated = $true
    $worker = Join-Path $base 'pixel-home'
    $apps = Join-Path $worker 'Applications'
    New-Item -ItemType Directory -Path $apps -Force | Out-Null
    Copy-Item (Join-Path $designer 'appsettings.json') $worker
    $sourceApp = Join-Path $designer "Applications/$appId"
    if (-not (Test-Path $sourceApp)) { throw "Prerequisite missing: Pixel Identity capture '$appId' is not present in the selected .NET 10 Designer inventory '$designer'. Use the .NET 10 inventory or add a supported capture fallback and retry the same capture request." }
    $sourceInventory = Split-Path $sourceApp -Parent
    $sourceInventoryHashBefore = Get-TreeHash $sourceInventory
    $runnerInventorySource = Join-Path $runner 'Applications'
    $runnerInventoryHashBefore = Get-TreeHash $runnerInventorySource
    Copy-Item $sourceApp $apps -Recurse

    # Stage only the settings, their declared references, shared script/IO assemblies,
    # and the Playwright provider assemblies needed by discovery and generated scripts.
    $sourceSettings = Get-Content (Join-Path $designer 'appsettings.json') -Raw | ConvertFrom-Json -DateKind String
    $referenceScope = $sourceSettings.applicationSettings
    foreach ($referenceName in 'defaultEditorReferences', 'defaultCodeReferences', 'defaultScriptReferences') {
        foreach ($relative in $referenceScope.$referenceName) {
            $source = [IO.Path]::GetFullPath((Join-Path $designer $relative))
            $relativePath = [IO.Path]::GetRelativePath($designer, $source)
            if ($relativePath -eq '..' -or $relativePath.StartsWith('..' + [IO.Path]::DirectorySeparatorChar)) { throw "Runtime reference escapes source runtime: $relative" }
            if (-not (Test-Path $source -PathType Leaf)) { throw "Configured runtime reference is missing: $source" }
            $destination = Join-Path $worker $relativePath
            New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
            Copy-Item $source $destination -Force
        }
    }
    foreach ($assembly in 'Pixel.Automation.IO.Components.dll', 'Pixel.Automation.Scripting.Components.dll',
            'Pixel.Automation.Web.Playwright.Components.dll', 'Microsoft.Playwright.dll') {
        $candidates = @(Get-ChildItem $designer -Recurse -File -Filter $assembly)
        if ($candidates.Count -eq 0) { throw "Required authoring reference is missing from the selected runtime: $assembly" }
        $preferred = $candidates | Sort-Object @{Expression={ if ((Split-Path $_.DirectoryName -Leaf) -eq [IO.Path]::GetFileNameWithoutExtension($assembly)) { 0 } elseif ((Split-Path $_.DirectoryName -Leaf) -eq 'Pixel.Automation.Web.Playwright.Components') { 1 } else { 2 } }}, FullName | Select-Object -First 1
        $relativePath = [IO.Path]::GetRelativePath($designer, $preferred.FullName)
        $destination = Join-Path $worker $relativePath
        New-Item -ItemType Directory -Path (Split-Path $destination) -Force | Out-Null
        Copy-Item $preferred.FullName $destination -Force
    }

    $appFile = Get-ChildItem (Join-Path $apps $appId) -Recurse -File -Filter '*.app' | Select-Object -First 1
    $app = Get-Content $appFile.FullName -Raw | ConvertFrom-Json -DateKind String
    $app.ApplicationDetails.TargetUri = 'http://127.0.0.1:45432/pauth'
    $app | ConvertTo-Json -Depth 100 | Set-Content -Encoding utf8 $appFile.FullName

    $resultFile = Join-Path $base 'application-ensure.json'
    Invoke-Cli @('application-ensure', '--pixel-home', $worker, '--applications', $apps,
        '--alias', 'pixel-identity-local', '--plugin', 'playwright', '--name', 'Pixel Identity',
        '--url', 'http://127.0.0.1:45432/pauth', '--browser', 'Chrome', '--screens', 'Login Screen,Register Screen',
        '--native-application-id', $appId, '--out', $resultFile) 0
    $ensured = Get-Content $resultFile -Raw | ConvertFrom-Json -DateKind String
    if ($ensured.ApplicationId -ne $appId) { throw "application-ensure resolved an unexpected native app ID: $($ensured.ApplicationId)" }
    $screens = @{}; foreach ($screen in $ensured.Screens.PSObject.Properties) { $screens[$screen.Name] = [string]$screen.Value }
    if (-not $screens['Login Screen'] -or -not $screens['Register Screen']) { throw 'application-ensure did not return both expected screen IDs.' }

    # Show creation of a separate local app and use its returned screen ID.
    $newAppFile = Join-Path $base 'new-application.json'
    Invoke-Cli @('application-ensure', '--pixel-home', $worker, '--applications', $apps,
        '--alias', 't13-new-app', '--plugin', 'playwright', '--name', 'T13 New App',
        '--url', 'http://127.0.0.1:45432/pauth', '--browser', 'Chrome', '--screens', 'T13 Home', '--out', $newAppFile) 0
    $newApp = Get-Content $newAppFile -Raw | ConvertFrom-Json -DateKind String
    $newScreenId = [string]$newApp.Screens.'T13 Home'
    if (-not $newScreenId) { throw 'New screen creation returned no native screen ID.' }
    $newProfile = Get-Content 'examples/authoring/profiles/pixel-identity-local-playwright.json' -Raw | ConvertFrom-Json -DateKind String
    $newProfile.key = 'pixel-identity-new-app-playwright'
    $newProfile.applications[0].workspaceAlias = 't13-new-app'
    $newProfile.applications[0] | Add-Member -NotePropertyName nativeApplicationId -NotePropertyValue $newApp.ApplicationId
    $newProfile.applications[0].screens = @([pscustomobject]@{ name = 'T13 Home'; nativeId = $newScreenId })
    $newProfile | ConvertTo-Json -Depth 100 | Set-Content -Encoding utf8 (Join-Path $base 'new-app-profile.json')

    $profilePath = Join-Path $base 'profile.json'
    $profile = Get-Content 'examples/authoring/profiles/pixel-identity-local-playwright.json' -Raw | ConvertFrom-Json -DateKind String
    $profileApp = $profile.applications[0]
    $profileApp | Add-Member -NotePropertyName nativeApplicationId -NotePropertyValue $appId
    foreach ($screen in $profileApp.screens) {
        $screenId = $screens[$screen.name]
        if ($screen.PSObject.Properties.Name -contains 'nativeId') { $screen.nativeId = $screenId }
        else { $screen | Add-Member -NotePropertyName nativeId -NotePropertyValue $screenId }
    }
    $profile | ConvertTo-Json -Depth 100 | Set-Content -Encoding utf8 $profilePath
    if ($profile.applications[0].launch.baseUrl -ne 'http://127.0.0.1:45432/pauth') { throw 'Profile and fixture launch URLs differ.' }
    foreach ($screen in $profileApp.screens) {
        if ($screen.nativeId -ne $screens[$screen.name]) { throw "Profile screen '$($screen.name)' does not use the ID returned by application-ensure." }
    }

    $request = (Resolve-Path 'examples/authoring/scenarios/pixel-identity-capture-request.json').Path
    $scenarioDoc = Get-Content 'examples/authoring/scenarios/pixel-identity-registration.json' -Raw | ConvertFrom-Json -DateKind String
    $workflowDoc = Get-Content 'examples/authoring/pixel-identity-smoke-plan.json' -Raw | ConvertFrom-Json -DateKind String
    $updateDoc = Get-Content 'examples/authoring/updates/pixel-identity-case-update.json' -Raw | ConvertFrom-Json -DateKind String
    $scenarioCheck = @($scenarioDoc.steps | ForEach-Object { $_.checks } | Where-Object { $_.key -eq 'email-domain' }) | Select-Object -First 1
    $planCheck = @($workflowDoc.scenarioChecks | Where-Object { $_.key -eq 'email-domain' }) | Select-Object -First 1
    $updateCheck = @($updateDoc.scenarioChecks | Where-Object { $_.key -eq 'email-domain' }) | Select-Object -First 1
    if (-not $scenarioCheck -or $scenarioCheck.comparison -ne 'contains' -or $scenarioCheck.expected -ne '@pixel.invalid' -or
        $planCheck.comparison -ne $scenarioCheck.comparison -or $planCheck.expected -ne $scenarioCheck.expected -or
        $updateCheck.comparison -ne $scenarioCheck.comparison -or $updateCheck.expected -ne $scenarioCheck.expected) {
        throw 'Scenario, WorkflowPlan, and update must preserve email-domain contains "@pixel.invalid".'
    }
    if ($workflowDoc.dataSources[0].code -notmatch 'gamma@pixel\.invalid' -or $workflowDoc.dataSources[0].code -notmatch 'alpha@pixel\.invalid' -or $workflowDoc.dataSources[0].code -notmatch 'beta@pixel\.invalid') {
        throw 'Smoke plan must include alpha, beta, and an additional valid gamma address.'
    }
    $capture = Get-ChildItem (Join-Path $apps $appId) -Recurse -File -Filter '*.dat' | Where-Object {
        (Get-Content $_.FullName -Raw | ConvertFrom-Json -DateKind String).ControlName -eq 'Register Link'
    } | Select-Object -First 1
    if (-not $capture) { throw 'Saved Register Link capture was not found in the staged inventory.' }
    $captureOriginal = $capture.FullName
    $captureHidden = Join-Path $base 'saved-register-link.dat'
    Move-Item $captureOriginal $captureHidden
    $missingContext = Join-Path $base 'context-missing'
    Invoke-Cli @('catalog', '--pixel-home', $worker, '--applications', $apps, '--out', $missingContext) 0
    $missingResolution = Join-Path $base 'resolution-missing'
    Invoke-Cli @('resolve-controls', '--request', $request, '--context', $missingContext, '--out', $missingResolution) 2
    $missingJson = Get-Content (Join-Path $missingResolution 'resolution.json') -Raw | ConvertFrom-Json -DateKind String
    $missingSteps = @($missingJson.steps | Where-Object { $_.instructionId -eq 'open-registration' })
    if ($missingSteps.Count -ne 1 -or $missingSteps[0].diagnosticCode -ne 'CONTROL_CAPTURE_REQUIRED') { throw 'Missing-capture result must identify exactly the open-registration instruction and CONTROL_CAPTURE_REQUIRED.' }
    Move-Item $captureHidden $captureOriginal
    $captureHidden = $null
    $context = Join-Path $base 'context'
    Invoke-Cli @('catalog', '--pixel-home', $worker, '--applications', $apps, '--out', $context) 0
    $refreshedResolution = Join-Path $base 'resolution-refreshed'
    Invoke-Cli @('resolve-controls', '--request', $request, '--context', $context, '--out', $refreshedResolution) 0
    $resolutionDoc = Get-Content (Join-Path $refreshedResolution 'resolution.json') -Raw | ConvertFrom-Json -DateKind String
    $resolvedSteps = @($resolutionDoc.steps | Where-Object { $_.instructionId -eq 'open-registration' })
    if ($resolutionDoc.status -ne 'resolved' -or $resolutionDoc.clarificationRequired -or $resolvedSteps.Count -ne 1 -or $resolvedSteps[0].status -ne 'matched' -or $resolvedSteps[0].candidates.Count -ne 1) {
        throw "Refreshed resolution must resolve exactly one matched open-registration candidate: $($resolutionDoc | ConvertTo-Json -Compress -Depth 8)"
    }
    $resolvedStep = $resolvedSteps[0]
    $resolvedControl = $resolvedStep.candidates[0]
    if ($resolvedControl.id -ne '036d00d9-74a2-4a9c-8a56-4ebc1c000a05') { throw 'Refreshed resolution returned the wrong control.' }
    if ($resolvedControl.applicationId -ne $appId -or $resolvedControl.id -ne '036d00d9-74a2-4a9c-8a56-4ebc1c000a05' -or $resolvedControl.version -ne '1.0' -or $resolvedControl.screenId -ne $screens['Login Screen']) {
        throw "Refreshed capture does not match workflow/profile binding: $($resolvedControl | ConvertTo-Json -Compress)."
    }
    $boundScreen = @($profileApp.screens | Where-Object { $_.name -eq 'Login Screen' }) | Select-Object -First 1
    $workflowCase = @($workflowDoc.fixtures[0].tests | Where-Object { $_.key -eq 'email-roundtrip' }) | Select-Object -First 1
    $workflowControl = [string](@($workflowCase.sequences[0].actions | Where-Object { $_.key -eq 'open-registration' })[0].control)
    if (-not $boundScreen -or $boundScreen.nativeId -ne $resolvedControl.screenId -or
        $workflowControl -ne "$appId/036d00d9-74a2-4a9c-8a56-4ebc1c000a05@1.0") {
        throw 'Resolved capture identity/screen does not match the profile screen and workflow control binding.'
    }
    if (-not (Test-ResolvedCapture $resolutionDoc $appId $boundScreen.nativeId)) { throw 'Strict capture resolution guard rejected the real result.' }
    $wrongResolutionProbe = $resolutionDoc | ConvertTo-Json -Depth 20 | ConvertFrom-Json -DateKind String
    $wrongResolutionProbe.status = 'clarify'
    $wrongResolutionProbe.clarificationRequired = $true
    if (Test-ResolvedCapture $wrongResolutionProbe $appId $boundScreen.nativeId) { throw 'Wrong/unresolved capture mutation probe was accepted.' }

    $serverScript = (Resolve-Path 'examples/authoring/pixel-identity-fixture/serve.ps1').Path
    $modeFile = Join-Path $base 'fixture-mode.txt'
    Set-Content -LiteralPath $modeFile -Value 'pass' -NoNewline
    $server = Start-Process pwsh -ArgumentList @('-NoProfile', '-File', $serverScript, '-ModeFile', $modeFile) -WorkingDirectory $repo -WindowStyle Hidden -PassThru
    $ready = $false
    for ($i=0; $i -lt 40; $i++) { try { Invoke-WebRequest 'http://127.0.0.1:45432/pauth' -UseBasicParsing | Out-Null; $ready=$true; break } catch { Start-Sleep -Milliseconds 250 } }
    if (-not $ready) { throw 'Local fixture did not start at http://127.0.0.1:45432/pauth.' }

    $compiled = Join-Path $base 'compiled.json'
    Invoke-Cli @('compile-plan', '--plan', 'examples/authoring/pixel-identity-smoke-plan.json', '--out', $compiled) 0
    $validation = Join-Path $base 'validation'
    Invoke-Cli @('validate', '--spec', $compiled, '--context', $context, '--out', $validation) 0
    $export = Join-Path $base 'export'
    Invoke-Cli @('export', '--spec', $compiled, '--context', $context, '--out', $export) 0
    $project = (Get-ChildItem (Join-Path $export 'Automations') -Directory | Select-Object -First 1).FullName
    $verification = Join-Path $base 'verification'
    Invoke-Cli @('verify', '--project', $project, '--context', $context, '--out', $verification) 0
    $runnerInventory = $apps
    $passWorkspace = Join-Path $base 'run-pass'
    Invoke-Cli @('run-local', '--project', $project, '--version', '1.0.0.0', '--fixture', 'Generated registration form',
        '--case', 'Email input and conditional file operation', '--runner', $runner, '--applications', $runnerInventory,
        '--workspace', $passWorkspace, '--out', (Join-Path $passWorkspace 'result.json')) 0
    $pass = Get-Content (Join-Path $passWorkspace 'result.json') -Raw | ConvertFrom-Json -DateKind String

    $passTeardown = Join-Path $passWorkspace 'runtime/T13-row-teardown.txt'
    $passTeardownLines = @(Get-Content $passTeardown)
    if ($pass.outcome -ne 'passed' -or $pass.rows.Count -ne 3 -or @($pass.rows | Where-Object outcome -ne 'passed').Count -ne 0 -or $passTeardownLines.Count -ne 3) { throw 'Pass run did not pass and tear down each of the three valid data rows.' }
    foreach ($email in 'alpha@pixel.invalid', 'beta@pixel.invalid', 'gamma@pixel.invalid') {
        if (@($passTeardownLines | Where-Object { $_ -eq $email }).Count -ne 1) { throw "Pass teardown evidence must contain '$email' exactly once." }
    }
    $duplicateTeardownRejected = $false
    $duplicateTeardownProbe = @($passTeardownLines | ForEach-Object { if ($_ -eq 'gamma@pixel.invalid') { 'alpha@pixel.invalid' } else { $_ } })
    try { Assert-RowTeardown $duplicateTeardownProbe } catch { $duplicateTeardownRejected = $true }
    if (-not $duplicateTeardownRejected) { throw 'Duplicate teardown mutation probe was not rejected.' }

    # Change only the fixture's observed value. The native project, assertion, and rows remain identical.
    Set-Content -LiteralPath $modeFile -Value 'wrong' -NoNewline
    $wrongWorkspace = Join-Path $base 'run-wrong'
    Invoke-Cli @('run-local', '--project', $project, '--version', '1.0.0.0', '--fixture', 'Generated registration form',
        '--case', 'Email input and conditional file operation', '--runner', $runner, '--applications', $runnerInventory,
        '--workspace', $wrongWorkspace, '--out', (Join-Path $wrongWorkspace 'result.json')) 1
    $wrong = Get-Content (Join-Path $wrongWorkspace 'result.json') -Raw | ConvertFrom-Json -DateKind String
    if ($wrong.outcome -ne 'assertionFailure' -or $wrong.rows.Count -ne 3 -or @($wrong.rows | Where-Object outcome -ne 'failed').Count -ne 0) { throw 'Negative run did not fail the unchanged assertion for all three rows.' }
    if ($wrong.fixtureId -ne $pass.fixtureId -or $wrong.caseId -ne $pass.caseId) { throw 'Negative run selected a different fixture or case from the baseline.' }
    $failedScenarioMappings = @($wrong.scenarioMappings | Where-Object { $_.scenarioStepKey -eq 'enter-email' -and $_.scenarioCheckKeys -contains 'email-domain' -and $_.fixtureId -eq $pass.fixtureId -and $_.caseId -eq $pass.caseId })
    $rowFailureEvidence = @($wrong.rows | Where-Object {
        $_.fixtureId -eq $pass.fixtureId -and $_.caseId -eq $pass.caseId -and $_.message -match 'expected.*@pixel\[\.\]invalid' -and $_.message -match 'wrong@example\.invalid'
    })
    if ($rowFailureEvidence.Count -ne 3) { throw 'Each failed row must carry the expected assertion evidence for the selected fixture and case.' }
    Assert-ScenarioMapping $wrong.scenarioMappings $pass.fixtureId $pass.caseId
    $missingMappingRejected = $false
    try { Assert-ScenarioMapping @($failedScenarioMappings | Select-Object -First 2) $pass.fixtureId $pass.caseId } catch { $missingMappingRejected = $true }
    if (-not $missingMappingRejected) { throw 'Missing-mapping mutation probe was not rejected.' }
    $wrongTeardown = Join-Path $wrongWorkspace 'runtime/T13-row-teardown.txt'
    $wrongTeardownLines = @(Get-Content $wrongTeardown)
    Assert-RowTeardown $wrongTeardownLines

    # Plan/apply the checked-in update against a fresh export containing a sibling case.
    $updateExport = Join-Path $base 'update-export'
    Invoke-Cli @('export', '--spec', $compiled, '--context', $context, '--out', $updateExport) 0
    $updateProject = (Get-ChildItem (Join-Path $updateExport 'Automations') -Directory | Select-Object -First 1).FullName
    function Get-ProjectFileHashes([string]$ProjectRoot) {
        $map = @{}
        foreach ($file in Get-ChildItem -LiteralPath $ProjectRoot -Recurse -File -Force) {
            $relative = [IO.Path]::GetRelativePath($ProjectRoot, $file.FullName).Replace('\','/')
            $map[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
        return $map
    }
    function Get-ReviewedProjectChanges($Before, $After, $Plan) {
        $actual = @(@($Before.Keys) + @($After.Keys) | Sort-Object -Unique | Where-Object {
            -not $Before.ContainsKey($_) -or -not $After.ContainsKey($_) -or $Before[$_] -ne $After[$_]
        } | ForEach-Object {
            [pscustomobject]@{ path = $_; operation = if (-not $Before.ContainsKey($_)) { 'add' } elseif (-not $After.ContainsKey($_)) { 'delete' } else { 'update' } }
        } | Sort-Object path, operation)
        $planned = @($Plan.changes | ForEach-Object { [pscustomobject]@{ path = ([string]$_.path).Replace('\','/'); operation = [string]$_.operation } } | Sort-Object path, operation)
        $matches = ($actual | ConvertTo-Json -Compress) -ceq ($planned | ConvertTo-Json -Compress)
        return [pscustomobject]@{ changes = $actual; planned = $planned; matches = $matches }
    }
    $projectHashesBeforePlan = Get-ProjectFileHashes $updateProject
    $refs = Join-Path $updateProject '1.0.0.0/References.ref'
    $refsHashBefore = $projectHashesBeforePlan['1.0.0.0/References.ref']
    $siblingProc = Get-ChildItem (Join-Path $updateProject '1.0.0.0') -Recurse -File -Filter '*.proc' | Where-Object { (Get-Content $_.FullName -Raw) -match 'Sibling health check' } | Select-Object -First 1
    if (-not $siblingProc) { throw 'Fresh export did not contain the sibling case native file.' }
    $siblingHashBefore = (Get-FileHash $siblingProc.FullName -Algorithm SHA256).Hash
    $updateArgs = @('--project', $updateProject, '--version', '1.0.0.0', '--fixture', $pass.fixtureId, '--test', $pass.caseId,
        '--spec', 'examples/authoring/updates/pixel-identity-case-update.json', '--context', $context)
    $updatePlan = Join-Path $base 'update-plan.json'
    Invoke-Cli (@('project-update-plan') + $updateArgs + @('--out', $updatePlan)) 0
    $reviewedPlan = Get-Content $updatePlan -Raw | ConvertFrom-Json -DateKind String
    $approvedPaths = @($reviewedPlan.changes | ForEach-Object { ([string]$_.path).Replace('\','/') })
    $selectedCaseRoot = "1.0.0.0/TestCases/$($pass.fixtureId)/$($pass.caseId)/"
    $updateJson = Get-Content 'examples/authoring/updates/pixel-identity-case-update.json' -Raw
    $updateSpec = Read-AuthoringJson $updateJson
    $initHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes([string]$updateSpec.fixtures[0].tests[0].initialization)))
    $initId = Get-StableId $updateSpec.namespace $updateSpec.name "initialization/$initHash"
    $caseFiles = @("${selectedCaseRoot}$($pass.caseId).csx", "${selectedCaseRoot}$($pass.caseId).test", "${selectedCaseRoot}$($pass.caseId).proc", "${selectedCaseRoot}init-$initId.csx")
    $caseProc = Join-Path $updateProject ($caseFiles[2])
    $baselineJson = Get-Content $compiled -Raw
    $baselineSpec = Read-AuthoringJson $baselineJson
    $generatedScripts = Get-UpdateScriptAllowlist $updateSpec $baselineSpec $updateProject $caseProc $pass.fixtureId $pass.caseId
    $fragmentProbe = Read-AuthoringJson $updateJson
    $fragmentProbe.fixtures[0].tests[0].steps[0].slots.Children[1].arguments.ClickOptions.templateBody = 'return'
    $fragmentRejected = $false
    try { Get-UpdateScriptAllowlist $fragmentProbe $baselineSpec $updateProject $caseProc $pass.fixtureId $pass.caseId | Out-Null } catch { $fragmentRejected = $_.Exception.Message -like '*differs from its unique baseline definition*' }
    if (-not $fragmentRejected) { throw 'Script fragment mutation was not rejected against the full baseline argument definition.' }
    $typeProbe = Read-AuthoringJson $updateJson
    $typeProbe.fixtures[0].tests[0].steps[0].slots.Children[1].arguments.ClickOptions.type = 'System.String'
    $typeRejected = $false
    try { Get-UpdateScriptAllowlist $typeProbe $baselineSpec $updateProject $caseProc $pass.fixtureId $pass.caseId | Out-Null } catch { $typeRejected = $_.Exception.Message -like '*differs from its unique baseline definition*' }
    if (-not $typeRejected) { throw 'Script argument type mutation was not rejected.' }
    $scopeProbe = Read-AuthoringJson $updateJson
    $scopeProbe.fixtures[0].tests[0].steps[0].slots.Children[1].arguments.ClickOptions.scope = 'script'
    $scopeRejected = $false
    try { Get-UpdateScriptAllowlist $scopeProbe $baselineSpec $updateProject $caseProc $pass.fixtureId $pass.caseId | Out-Null } catch { $scopeRejected = $_.Exception.Message -like "*field 'scope' differs*" }
    if (-not $scopeRejected) { throw 'Script argument scope-only mutation was not rejected.' }
    $ambiguousBaseline = Read-AuthoringJson $baselineJson
    $ambiguousTest = $ambiguousBaseline.fixtures[0].tests[0]
    $ambiguousStep = Get-UniqueMatch @(Get-KeyedNodes $ambiguousTest) { $_.key -ceq 'open-registration' } 'baseline open-registration step for mutation probe'
    $ambiguousTest.steps = @($ambiguousStep, $ambiguousStep)
    $ambiguousStepRejected = $false
    try { Get-UpdateScriptAllowlist $updateSpec $ambiguousBaseline $updateProject $caseProc $pass.fixtureId $pass.caseId | Out-Null } catch { $ambiguousStepRejected = $_.Exception.Message -like '*exactly one baseline step*' }
    if (-not $ambiguousStepRejected) { throw 'Ambiguous baseline step mutation was not rejected.' }
    $wrongFixtureIdRejected = $false
    try { Get-UpdateScriptAllowlist $updateSpec $baselineSpec $updateProject $caseProc ([guid]::NewGuid().ToString()) $pass.caseId | Out-Null } catch { $wrongFixtureIdRejected = $_.Exception.Message -like '*exactly one compiled fixture ID*' }
    $wrongCaseIdRejected = $false
    try { Get-UpdateScriptAllowlist $updateSpec $baselineSpec $updateProject $caseProc $pass.fixtureId ([guid]::NewGuid().ToString()) | Out-Null } catch { $wrongCaseIdRejected = $_.Exception.Message -like '*exactly one compiled case ID*' }
    function Test-ArgumentMismatchBeforeNativeRead($CandidateSpec, $Baseline, [string]$Field, [string]$FixtureId, [string]$CaseId) {
        try {
            Get-UpdateScriptAllowlist $CandidateSpec $Baseline 'unused' 'E:\missing-before-native-read.proc' $FixtureId $CaseId | Out-Null
            return $false
        } catch {
            return $_.Exception.Message -like "*field '$Field' differs*"
        }
    }
    function New-RawArgumentProbeSpec($ValueJson, $BindingJson) {
        $definition = @('"mode":"script"', '"templateBody":"return 1;"')
        if ($null -ne $ValueJson) { $definition += '"value":' + $ValueJson }
        if ($null -ne $BindingJson) { $definition += '"binding":' + $BindingJson }
        $document = '{"namespace":"' + $baselineSpec.namespace + '","name":"' + $baselineSpec.name + '","fixtures":[{"key":"registration","tests":[{"key":"email-roundtrip","steps":[{"key":"open-registration","arguments":{"Probe":{' + ($definition -join ',') + '}},"slots":{}}]}]}]}'
        return Read-AuthoringJson $document
    }
    function Test-RawValueMismatchBeforeNativeRead($BeforeJson, $AfterJson) {
        $rawBaseline = New-RawArgumentProbeSpec $BeforeJson $null
        $rawUpdate = New-RawArgumentProbeSpec $AfterJson $null
        $rawFixtureId = Get-StableId $rawBaseline.namespace $rawBaseline.name 'fixture/registration'
        $rawCaseId = Get-StableId $rawBaseline.namespace $rawBaseline.name 'test/email-roundtrip'
        return Test-ArgumentMismatchBeforeNativeRead $rawUpdate $rawBaseline 'value' $rawFixtureId $rawCaseId
    }
    function Test-RawValueEquivalentReachesNativeRead($BeforeJson, $AfterJson) {
        $rawBaseline = New-RawArgumentProbeSpec $BeforeJson $null
        $rawUpdate = New-RawArgumentProbeSpec $AfterJson $null
        $rawFixtureId = Get-StableId $rawBaseline.namespace $rawBaseline.name 'fixture/registration'
        $rawCaseId = Get-StableId $rawBaseline.namespace $rawBaseline.name 'test/email-roundtrip'
        try {
            Get-UpdateScriptAllowlist $rawUpdate $rawBaseline 'unused' 'E:\missing-before-native-read.proc' $rawFixtureId $rawCaseId | Out-Null
            return $false
        } catch {
            return $_.Exception.Message -like "*E:\missing-before-native-read.proc*does not exist*"
        }
    }
    function Test-RawBindingMismatchBeforeNativeRead($BeforeJson, $AfterJson) {
        $rawBaseline = New-RawArgumentProbeSpec $null $BeforeJson
        $rawUpdate = New-RawArgumentProbeSpec $null $AfterJson
        $rawFixtureId = Get-StableId $rawBaseline.namespace $rawBaseline.name 'fixture/registration'
        $rawCaseId = Get-StableId $rawBaseline.namespace $rawBaseline.name 'test/email-roundtrip'
        return Test-ArgumentMismatchBeforeNativeRead $rawUpdate $rawBaseline 'binding' $rawFixtureId $rawCaseId
    }
    function Set-ArgumentProbeField($Spec, [string]$Field, $Value, [switch]$Remove) {
        $test = Get-UniqueMatch $Spec.fixtures[0].tests { $_.key -ceq 'email-roundtrip' } 'probe case'
        $step = Get-UniqueMatch @(Get-KeyedNodes $test) { $_.key -ceq 'open-registration' } 'probe step'
        $definition = $step.arguments.ClickOptions
        if ($Remove) { $definition.PSObject.Properties.Remove($Field) }
        else { $definition | Add-Member -NotePropertyName $Field -NotePropertyValue $Value -Force }
    }
    # Baseline omits default-valued fields while the update spells them out. This must
    # pass the same guard used by a real update, through native dependency validation.
    $defaultsBaseline = Read-AuthoringJson $baselineJson
    $defaultsUpdate = Read-AuthoringJson $updateJson
    foreach ($defaultField in 'type','binding','scope','imports') { Set-ArgumentProbeField $defaultsBaseline $defaultField $null -Remove }
    $equivalentDefaultsAccepted = $false
    try {
        Get-UpdateScriptAllowlist $defaultsUpdate $defaultsBaseline $updateProject $caseProc $pass.fixtureId $pass.caseId | Out-Null
        $equivalentDefaultsAccepted = $true
    } catch { $equivalentDefaultsError = $_.Exception.Message }
    if (-not $equivalentDefaultsAccepted) { throw "Equivalent ArgumentSpec defaults were rejected: $equivalentDefaultsError" }
    $typedComparisonsRejected = @()
    $omittedNullProbe = Read-AuthoringJson $updateJson
    $omittedNullProbe.fixtures[0].tests[0].steps[0].slots.Children[1].arguments.ClickOptions | Add-Member -NotePropertyName value -NotePropertyValue $null
    $omittedValueVersusNullRejected = Test-ArgumentMismatchBeforeNativeRead $omittedNullProbe $baselineSpec 'value' $pass.fixtureId $pass.caseId
    $typedComparisonsRejected += $omittedValueVersusNullRejected
    $omittedValueVersusEmptyArrayRejected = Test-RawValueMismatchBeforeNativeRead $null '[]'
    $typedComparisonsRejected += $omittedValueVersusEmptyArrayRejected
    $scalarVersusArrayRejected = Test-RawValueMismatchBeforeNativeRead '1' '[1]'
    $typedComparisonsRejected += $scalarVersusArrayRejected
    $nullBindingVersusLiteralRejected = Test-RawBindingMismatchBeforeNativeRead 'null' '"<null>"'
    $typedComparisonsRejected += $nullBindingVersusLiteralRejected
    $nullTemplateBaseline = Read-AuthoringJson $baselineJson
    $nullTemplateStep = Get-UniqueMatch @(Get-KeyedNodes $nullTemplateBaseline.fixtures[0].tests[0]) { $_.key -ceq 'open-registration' } 'baseline click step'
    $nullTemplateStep.arguments.ClickOptions.templateBody = $null
    $emptyTemplateProbe = Read-AuthoringJson $updateJson
    $emptyTemplateProbe.fixtures[0].tests[0].steps[0].slots.Children[1].arguments.ClickOptions.templateBody = ''
    $typedComparisonsRejected += Test-ArgumentMismatchBeforeNativeRead $emptyTemplateProbe $nullTemplateBaseline 'templateBody' $pass.fixtureId $pass.caseId
    $dateBaseline = Read-AuthoringJson $baselineJson
    $dateProbe = Read-AuthoringJson $updateJson
    $dateStep = Get-UniqueMatch @(Get-KeyedNodes $dateBaseline.fixtures[0].tests[0]) { $_.key -ceq 'open-registration' } 'baseline click step for timestamp probe'
    $dateUpdateStep = Get-UniqueMatch @(Get-UpdateSteps @($dateProbe.fixtures[0].tests[0].steps)) { $_.key -ceq 'open-registration' } 'update click step for timestamp probe'
    $dateStep.arguments.ClickOptions.templateBody = (Read-AuthoringJson '{"templateBody":"2026-11-12T00:00:00Z"}').templateBody
    $dateUpdateStep.arguments.ClickOptions.templateBody = (Read-AuthoringJson '{"templateBody":"2026-11-12T00:00:00.000Z"}').templateBody
    $timestampFormattingRejected = Test-ArgumentMismatchBeforeNativeRead $dateProbe $dateBaseline 'templateBody' $pass.fixtureId $pass.caseId
    $typedComparisonsRejected += $timestampFormattingRejected
    $precisionRejected = Test-RawValueMismatchBeforeNativeRead '0.1234567890123456789012345' '0.1234567890123456789012346'
    $arrayPrecisionRejected = Test-RawValueMismatchBeforeNativeRead '[0.1234567890123456789012345]' '[0.1234567890123456789012346]'
    $nestedObjectRejected = Test-RawValueMismatchBeforeNativeRead '{"count":1}' '{"count":2}'
    $caseSensitiveKeysRejected = Test-RawValueMismatchBeforeNativeRead '{"Code":1,"code":2}' '{"Code":9,"code":2}'
    $equivalentJsonFormattingAccepted = Test-RawValueEquivalentReachesNativeRead '{"count":1,"label":"a"}' '{ "label": "\u0061", "count": 1 }'
    $equivalentJsonArrayFormattingAccepted = Test-RawValueEquivalentReachesNativeRead '[{"count":1,"label":"a"}]' '[ { "label": "\u0061", "count": 1 } ]'
    $readerScriptBlock = (Get-Command ConvertFrom-JsonPreservingNumbers).ScriptBlock
    $doubleReaderScriptBlock = [scriptblock]::Create($readerScriptBlock.ToString().Replace('$Element.Clone()', '[System.Text.Json.JsonSerializer]::SerializeToElement[double]($Element.GetDouble(), [System.Text.Json.JsonSerializerOptions]$null)'))
    $doubleConversionBreaksPrecisionProbe = $false
    try {
        Set-Item Function:ConvertFrom-JsonPreservingNumbers -Value $doubleReaderScriptBlock
        $roundedValuesReachNativeRead = Test-RawValueEquivalentReachesNativeRead '0.1234567890123456789012345' '0.1234567890123456789012346'
        $doubleConversionBreaksPrecisionProbe = $roundedValuesReachNativeRead
    } finally {
        Set-Item Function:ConvertFrom-JsonPreservingNumbers -Value $readerScriptBlock
    }
    $precisionTimestampBaseline = Read-AuthoringJson '{"templateBody":"2026-11-12T00:00:00Z"}'
    $precisionTimestampUpdate = Read-AuthoringJson '{"templateBody":"2026-11-12T00:00:00.000Z"}'
    if (-not [string]::Equals($precisionTimestampBaseline.templateBody, '2026-11-12T00:00:00Z', [StringComparison]::Ordinal) -or
        -not [string]::Equals($precisionTimestampUpdate.templateBody, '2026-11-12T00:00:00.000Z', [StringComparison]::Ordinal)) {
        throw 'Timestamp strings were not preserved as exact strings by the authoring JSON reader.'
    }
    $unicodeBaseline = Read-AuthoringJson $baselineJson
    $unicodeProbe = Read-AuthoringJson $updateJson
    $unicodeStep = Get-UniqueMatch @(Get-KeyedNodes $unicodeBaseline.fixtures[0].tests[0]) { $_.key -ceq 'open-registration' } 'baseline click step for Unicode probe'
    $unicodeUpdateStep = Get-UniqueMatch @(Get-UpdateSteps @($unicodeProbe.fixtures[0].tests[0].steps)) { $_.key -ceq 'open-registration' } 'update click step for Unicode probe'
    $unicodeStep.arguments.ClickOptions.templateBody = 'return "' + [char]0xE9 + '";'
    $unicodeUpdateStep.arguments.ClickOptions.templateBody = 'return "e' + [char]0x301 + '";'
    $unicodeRejected = Test-ArgumentMismatchBeforeNativeRead $unicodeProbe $unicodeBaseline 'templateBody' $pass.fixtureId $pass.caseId
    if (@($typedComparisonsRejected | Where-Object { -not $_ }).Count -gt 0 -or -not $unicodeRejected -or -not $precisionRejected -or -not $arrayPrecisionRejected -or -not $nestedObjectRejected -or -not $caseSensitiveKeysRejected -or -not $doubleConversionBreaksPrecisionProbe -or -not $equivalentJsonFormattingAccepted -or -not $equivalentJsonArrayFormattingAccepted) { throw 'JSON value or script mutation probes failed or reached the wrong guard boundary.' }
    if (-not $wrongFixtureIdRejected -or -not $wrongCaseIdRejected -or @($typedComparisonsRejected | Where-Object { -not $_ }).Count -gt 0 -or -not $unicodeRejected -or -not $precisionRejected -or -not $arrayPrecisionRejected -or -not $nestedObjectRejected -or -not $caseSensitiveKeysRejected -or -not $doubleConversionBreaksPrecisionProbe -or -not $equivalentJsonFormattingAccepted -or -not $equivalentJsonArrayFormattingAccepted) { throw "Mutation probes failed. fixture=$wrongFixtureIdRejected case=$wrongCaseIdRejected typed=$($typedComparisonsRejected -join ',') precision=$precisionRejected arrayPrecision=$arrayPrecisionRejected nested=$nestedObjectRejected caseKeys=$caseSensitiveKeysRejected doubleMutation=$doubleConversionBreaksPrecisionProbe equalFormatting=$equivalentJsonFormattingAccepted equalArrayFormatting=$equivalentJsonArrayFormattingAccepted unicode=$unicodeRejected" }
    $allowedMetadata = @('1.0.0.0/Temp/.pixel-authoring-cases.json', '1.0.0.0/Temp/provenance.json')
    Assert-UpdateScope $reviewedPlan.changes $selectedCaseRoot $caseFiles $generatedScripts $allowedMetadata
    if (@($approvedPaths | Select-Object -Unique).Count -ne $approvedPaths.Count) { throw 'Update plan contains duplicate paths.' }
    $scopeMutationResults = @()
    foreach ($unrelatedPath in '1.0.0.0/Scripts/unrelated-probe.csx', "${selectedCaseRoot}unrelated.probe", '1.0.0.0/References.ref') {
        $badPlanProbe = @($reviewedPlan.changes) + @([pscustomobject]@{ path = $unrelatedPath; operation = 'add' })
        $rejected = $false
        try { Assert-UpdateScope $badPlanProbe $selectedCaseRoot $caseFiles $generatedScripts $allowedMetadata } catch { $rejected = $_.Exception.Message -like '*outside the independent case scope*' }
        if (-not $rejected) { throw "Unrelated-file update-plan mutation was not rejected: $unrelatedPath" }
        $scopeMutationResults += [pscustomobject]@{ path = $unrelatedPath; rejectedBeforeApply = $true }
    }
    $updateApplied = Join-Path $base 'update-applied.json'
    Invoke-Cli (@('project-update-apply') + $updateArgs + @('--plan', $updatePlan, '--out', $updateApplied)) 0
    $projectHashesAfterApply = Get-ProjectFileHashes $updateProject
    $applyComparison = Get-ReviewedProjectChanges $projectHashesBeforePlan $projectHashesAfterApply $reviewedPlan
    $actualChanges = $applyComparison.changes
    $plannedChanges = $applyComparison.planned
    $actualChangedPaths = @($actualChanges | ForEach-Object path)
    if (-not $applyComparison.matches) { throw "Actual path/operation set differs from plan. Actual=$($actualChanges | ConvertTo-Json -Compress) Planned=$($plannedChanges | ConvertTo-Json -Compress)" }
    $hiddenProbe = Join-Path $updateProject '1.0.0.0/.hidden-snapshot-probe'
    $hiddenSnapshotDetected = $false
    try {
        Set-Content -LiteralPath $hiddenProbe -Value 'snapshot probe' -NoNewline
        $hiddenItem = Get-Item -LiteralPath $hiddenProbe
        $hiddenItem.Attributes = $hiddenItem.Attributes -bor [IO.FileAttributes]::Hidden
        $hiddenSnapshot = Get-ProjectFileHashes $updateProject
        $hiddenComparison = Get-ReviewedProjectChanges $projectHashesBeforePlan $hiddenSnapshot $reviewedPlan
        $probeChanges = $hiddenComparison.changes
        $normalPlusHidden = @($plannedChanges) + @([pscustomobject]@{ path = '1.0.0.0/.hidden-snapshot-probe'; operation = 'add' }) | Sort-Object path, operation
        $hiddenDeltaExact = ($probeChanges | ConvertTo-Json -Compress) -ceq ($normalPlusHidden | ConvertTo-Json -Compress)
        $hiddenSnapshotDetected = $hiddenSnapshot.ContainsKey('1.0.0.0/.hidden-snapshot-probe') -and
            @($probeChanges | Where-Object { $_.path -eq '1.0.0.0/.hidden-snapshot-probe' -and $_.operation -eq 'add' }).Count -eq 1 -and
            $hiddenDeltaExact -and -not $hiddenComparison.matches
    } finally { if (Test-Path -LiteralPath $hiddenProbe) { Remove-Item -LiteralPath $hiddenProbe -Force } }
    if (-not $hiddenSnapshotDetected) { throw 'Hidden-file snapshot mutation was not detected.' }
    $caseStore = Get-Content (Join-Path $updateProject '1.0.0.0/Temp/.pixel-authoring-cases.json') -Raw | ConvertFrom-Json -DateKind String
    $updatedCaseRecord = $caseStore.'email-roundtrip'
    if ($updatedCaseRecord.testId -ne $pass.caseId -or $updatedCaseRecord.scenarioChecks[0].key -ne 'email-domain') { throw 'Updated native case receipt did not preserve its scenario case/check keys and native case ID.' }
    $provenance = Get-Content (Join-Path $updateProject '1.0.0.0/Temp/provenance.json') -Raw | ConvertFrom-Json -DateKind String
    $checkOrigin = $provenance.PSObject.Properties | Where-Object Name -eq "$($pass.caseId)/check-email" | Select-Object -First 1
    if (-not $checkOrigin -or $checkOrigin.Value.scenarioStepKey -ne 'enter-email' -or $checkOrigin.Value.scenarioCheckKeys -notcontains 'email-domain') { throw 'Updated native provenance lost scenario step/check keys.' }
    $refsHashAfter = (Get-FileHash $refs -Algorithm SHA256).Hash
    $siblingHashAfter = (Get-FileHash $siblingProc.FullName -Algorithm SHA256).Hash
    if ($refsHashBefore -ne $refsHashAfter -or $siblingHashBefore -ne $siblingHashAfter) { throw 'Update changed References.ref or sibling case bytes.' }
    $siblingPrefix = [IO.Path]::GetRelativePath($updateProject, (Split-Path $siblingProc.FullName -Parent)).Replace('\','/')
    $siblingTreeBefore = @($projectHashesBeforePlan.Keys | Where-Object { $_ -like "$siblingPrefix/*" } | Sort-Object)
    $siblingTreeAfter = @($projectHashesAfterApply.Keys | Where-Object { $_ -like "$siblingPrefix/*" } | Sort-Object)
    if (Compare-Object $siblingTreeBefore $siblingTreeAfter) { throw 'Sibling case subtree file list changed during update.' }
    $siblingHashesBefore = @(); $siblingHashesAfter = @()
    foreach ($path in $siblingTreeBefore) {
        if ($projectHashesBeforePlan[$path] -ne $projectHashesAfterApply[$path]) { throw "Sibling case subtree changed: $path" }
        $siblingHashesBefore += [pscustomobject]@{ path = $path; sha256 = $projectHashesBeforePlan[$path] }
        $siblingHashesAfter += [pscustomobject]@{ path = $path; sha256 = $projectHashesAfterApply[$path] }
    }
    $updatedWorkspace = Join-Path $base 'run-after-update'
    Set-Content -LiteralPath $modeFile -Value 'pass' -NoNewline
    Invoke-Cli @('run-local', '--project', $updateProject, '--version', '1.0.0.0', '--fixture', $pass.fixtureId, '--case', $pass.caseId,
        '--runner', $runner, '--applications', $runnerInventory, '--workspace', $updatedWorkspace, '--out', (Join-Path $updatedWorkspace 'result.json')) 0
    $updated = Get-Content (Join-Path $updatedWorkspace 'result.json') -Raw | ConvertFrom-Json -DateKind String
    if ($updated.caseId -ne $pass.caseId -or $updated.outcome -ne 'passed' -or $updated.rows.Count -ne 3 -or @($updated.rows | Where-Object outcome -ne 'passed').Count -ne 0) { throw 'Post-update run did not pass all three rows with the selected native case ID.' }

    $sourceInventoryHashAfter = Get-TreeHash $sourceInventory
    if ($sourceInventoryHashBefore -ne $sourceInventoryHashAfter) { throw 'Source Designer capture inventory changed during quickstart.' }
    $runnerInventoryHashAfter = Get-TreeHash $runnerInventorySource
    if ($runnerInventoryHashBefore -ne $runnerInventoryHashAfter) { throw 'Built runner application inventory changed during quickstart.' }
    [pscustomobject]@{
        Scratch = $base; ApplicationId = $appId; ScreenIds = $screens; NewApplicationId = $newApp.ApplicationId
        NewScreenId = $newScreenId; NewProfileScreenId = $newProfile.applications[0].screens[0].nativeId
        MissingCaptureDiagnostic = $missingJson.steps[0].diagnosticCode
        RefreshedCaptureStatus = $resolutionDoc.status; RefreshedCaptureId = $resolvedControl.id
        RefreshedCaptureVersion = $resolvedControl.version; RefreshedCaptureScreenId = $resolvedControl.screenId
        PassExit = 0; PassOutcome = $pass.outcome; PassRows = @($pass.rows | ForEach-Object outcome)
        NegativeExit = 1; NegativeOutcome = $wrong.outcome; NegativeRows = @($wrong.rows | ForEach-Object outcome)
        NegativeScenarioMappings = @($failedScenarioMappings | ForEach-Object { [pscustomobject]@{ step = $_.scenarioStepKey; checks = $_.scenarioCheckKeys } })
        PassPerRowTeardownCount = $passTeardownLines.Count; NegativePerRowTeardownCount = $wrongTeardownLines.Count
        DuplicateTeardownProbeLines = $duplicateTeardownProbe; DuplicateTeardownRejected = $duplicateTeardownRejected
        TeardownMarker = (Test-Path $wrongTeardown)
        FixtureId = $pass.fixtureId; CaseId = $pass.caseId; UpdatedCaseId = $updated.caseId
        ReferencesBefore = $refsHashBefore; ReferencesAfter = $refsHashAfter
        SiblingFile = $siblingProc.FullName; SiblingBefore = $siblingHashBefore; SiblingAfter = $siblingHashAfter
        SiblingSubtreeFileCount = $siblingTreeBefore.Count; SiblingSubtreeHashesBefore = $siblingHashesBefore
        SiblingSubtreeHashesAfter = $siblingHashesAfter; ScopeMutationProbes = $scopeMutationResults
        ScriptFragmentProbeRejected = $fragmentRejected
        ScriptTypeProbeRejected = $typeRejected
        ScriptScopeProbeRejected = $scopeRejected
        AmbiguousBaselineStepProbeRejected = $ambiguousStepRejected
        WrongFixtureIdProbeRejected = $wrongFixtureIdRejected
        WrongCaseIdProbeRejected = $wrongCaseIdRejected
        EquivalentArgumentDefaultsAccepted = $equivalentDefaultsAccepted
        OmittedValueVsExplicitNullRejected = $omittedValueVersusNullRejected
        OmittedValueVsEmptyArrayRejected = $omittedValueVersusEmptyArrayRejected
        ScalarVsSingletonArrayRejected = $scalarVersusArrayRejected
        NullBindingVsLiteralRejected = $nullBindingVersusLiteralRejected
        NullTemplateVsEmptyStringRejected = $typedComparisonsRejected[4]
        TimestampStringPairRejected = $timestampFormattingRejected
        TimestampStringValues = @('2026-11-12T00:00:00Z','2026-11-12T00:00:00.000Z')
        HighPrecisionNumberPairRejected = $precisionRejected
        HighPrecisionNumberValues = @('0.1234567890123456789012345','0.1234567890123456789012346')
        HighPrecisionArrayPairRejected = $arrayPrecisionRejected
        NestedObjectNumberPairRejected = $nestedObjectRejected
        CaseSensitiveObjectKeysRejected = $caseSensitiveKeysRejected
        DoubleConversionMutationBreaksPrecisionProbe = $doubleConversionBreaksPrecisionProbe
        EquivalentJsonFormattingAccepted = $equivalentJsonFormattingAccepted
        EquivalentJsonArrayFormattingAccepted = $equivalentJsonArrayFormattingAccepted
        TypedArgumentShapeProbesRejected = $typedComparisonsRejected
        UnicodeScriptProbeRejected = $unicodeRejected
        HiddenFileSnapshotProbeDetected = $hiddenSnapshotDetected
        ReviewedChanges = $plannedChanges; ActualChanges = $actualChanges
        ReviewedUpdatePaths = $approvedPaths; ActualChangedPaths = $actualChangedPaths
        UpdatedOutcome = $updated.outcome; UpdatedRows = @($updated.rows | ForEach-Object outcome)
        SourceInventory = $sourceInventory; SourceInventoryHashBefore = $sourceInventoryHashBefore
        SourceInventoryHashAfter = $sourceInventoryHashAfter; SourceInventoryUnchanged = $sourceInventoryHashBefore -eq $sourceInventoryHashAfter
        RunnerInventory = $runnerInventorySource; RunnerInventoryHashBefore = $runnerInventoryHashBefore
        RunnerInventoryHashAfter = $runnerInventoryHashAfter; RunnerInventoryUnchanged = $runnerInventoryHashBefore -eq $runnerInventoryHashAfter
    } | ConvertTo-Json -Depth 20
}
finally {
    if ($captureHidden -and (Test-Path $captureHidden) -and $captureOriginal) {
        $parent = Split-Path $captureOriginal
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
        Move-Item $captureHidden $captureOriginal -Force
    }
    if ($modeFile -and (Test-Path $modeFile)) { Remove-Item -LiteralPath $modeFile -Force }
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue }
    Pop-Location
    if ($rootCreated -and -not $KeepArtifacts -and $base -and (Test-Path $base)) { Remove-Item $base -Recurse -Force }
}
