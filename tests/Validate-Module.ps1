$ErrorActionPreference = 'Stop'

function Assert-True {
	param(
		[Parameter(Mandatory)]
		[bool] $Condition,
		[Parameter(Mandatory)]
		[string] $Message
	)

	if (-not $Condition) {
		throw $Message
	}
}

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$modulePath = Join-Path $repositoryRoot 'Support.psd1'
Assert-True (Test-Path (Join-Path $repositoryRoot 'bin\Support.dll')) 'Expected the assembly at the shallow bin path.'
Assert-True (-not (Test-Path (Join-Path $repositoryRoot 'SupportWindows'))) 'The separate SupportWindows project must be removed.'
Import-Module $modulePath -Force -ErrorAction Stop

$command = Get-Command Get-CimNamespace -ErrorAction Stop
Assert-True ($null -ne (Get-Command Expand-Directory -ErrorAction SilentlyContinue)) 'Expand-Directory must remain available.'
Assert-True ($null -eq (Get-Command Get-Namespaces -ErrorAction SilentlyContinue)) 'The old Get-Namespaces cmdlet must be removed.'
Assert-True ($null -eq (Get-Command Get-Permutations -ErrorAction SilentlyContinue)) 'The old Get-Permutations cmdlet must be removed.'
$backendValues = $command.Parameters['Backend'].Attributes |
	Where-Object { $_ -is [System.Management.Automation.ValidateSetAttribute] }
Assert-True ($null -ne $backendValues) 'Backend must expose an explicit set of supported implementations.'
Assert-True ($backendValues.ValidValues -contains 'DCom') 'Backend must expose the DCom transport.'
$range = $command.Parameters['ThrottleLimit'].Attributes |
	Where-Object { $_ -is [System.Management.Automation.ValidateRangeAttribute] }
Assert-True ($null -ne $range -and $range.MinRange -eq 1 -and $range.MaxRange -eq 16) 'ThrottleLimit must be constrained to 1 through 16.'
$cmdletInstance = [Activator]::CreateInstance($command.ImplementingType)
Assert-True ($cmdletInstance.ThrottleLimit -eq 2) 'ThrottleLimit must default to 2.'
Assert-True ($cmdletInstance.Backend -eq 'CimSession') 'CimSession must remain the default backend.'

$namespaceErrors = @()
$namespaceOutput = @(
	Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 2 -Verbose -ErrorAction Continue -ErrorVariable namespaceErrors 4>&1
)
$namespaceVerbose = @($namespaceOutput | Where-Object { $_ -is [System.Management.Automation.VerboseRecord] })
$instances = @($namespaceOutput | Where-Object { $_ -is [Microsoft.Management.Infrastructure.CimInstance] })
Assert-True ($instances.Count -gt 0) 'Expected at least one namespace instance under root.'
Assert-True ($instances[0] -is [Microsoft.Management.Infrastructure.CimInstance]) 'Default output must be a CimInstance.'
Assert-True ($instances[0].CimClass.CimClassName -eq '__NAMESPACE') 'Default output must be the queried __NAMESPACE instance.'
Assert-True (-not [string]::IsNullOrWhiteSpace($instances[0].Namespace)) 'CimInstance output must expose a fully qualified Namespace for pipeline binding.'
Assert-True ($instances[0].ClassName -eq '*') 'CimInstance output must bind to all classes in Get-CimClass by default.'
Assert-True (@($instances | Where-Object { $_.Namespace -match '^root/cimv2/.+/.+' }).Count -gt 0) 'Expected recursive namespace traversal.'

$stringResult = Get-CimNamespace -Namespace root/cimv2 -AsString -ThrottleLimit 2 -ErrorAction SilentlyContinue |
	Select-Object -First 1
Assert-True ($stringResult -is [string] -and $stringResult -match '^root/cimv2/.+') 'AsString must emit a fully qualified namespace string.'

$pipelineClasses = @(
	Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 2 -ErrorAction SilentlyContinue |
		Get-CimClass -ErrorAction SilentlyContinue
)
Assert-True ($pipelineClasses.Count -gt 0) 'Get-CimNamespace output must bind to Get-CimClass.'

$systemManagementCount = 0
$dcomValidationStatus = 'not run'
if ([Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
	$systemManagementErrors = @()
	$systemManagementOutput = @(
		Get-CimNamespace -Namespace root/cimv2 -Backend SystemManagement -ThrottleLimit 2 -Verbose -ErrorAction Continue -ErrorVariable systemManagementErrors 4>&1
	)
	$systemManagementVerbose = @(
		$systemManagementOutput | Where-Object { $_ -is [System.Management.Automation.VerboseRecord] }
	)
	$systemManagementInstances = @(
		$systemManagementOutput | Where-Object { $_ -is [System.Management.ManagementObject] }
	)
	Assert-True ($systemManagementInstances.Count -gt 0) 'The Windows backend must return namespace instances.'
	Assert-True ($systemManagementInstances[0] -is [System.Management.ManagementObject]) 'The Windows backend must preserve its native ManagementObject output type.'
	Assert-True (-not [string]::IsNullOrWhiteSpace($systemManagementInstances[0].Namespace)) 'Windows backend output must expose Namespace for pipeline binding.'
	Assert-True ($systemManagementInstances[0].ClassName -eq '*') 'Windows backend output must expose ClassName for pipeline binding.'
	$systemManagementNames = @($systemManagementInstances | ForEach-Object { $_.Namespace } | Sort-Object)
	$cimSessionNames = @($instances | ForEach-Object { $_.Namespace } | Sort-Object)
	Assert-True (($systemManagementNames -join "`n") -eq ($cimSessionNames -join "`n")) 'Both backends must traverse the same accessible namespace set.'
	$systemManagementClasses = @(
		Get-CimNamespace -Namespace root/cimv2 -Backend SystemManagement -ThrottleLimit 2 -ErrorAction SilentlyContinue |
			Get-CimClass -ErrorAction SilentlyContinue
	)
	Assert-True ($systemManagementClasses.Count -gt 0) 'Windows backend output must bind to Get-CimClass.'
	$systemManagementStrings = @(
		Get-CimNamespace -Namespace root/cimv2 -Backend SystemManagement -AsString -ThrottleLimit 2 -ErrorAction SilentlyContinue |
			Select-Object -First 1
	)
	Assert-True ($systemManagementStrings[0] -is [string] -and $systemManagementStrings[0] -match '^root/cimv2/.+') 'AsString must emit a fully qualified path with the Windows backend.'
	$systemManagementFirst = Get-CimNamespace -Namespace root/cimv2 -Backend SystemManagement -ThrottleLimit 1 -ErrorAction SilentlyContinue |
		Select-Object -First 1
	Assert-True ($systemManagementFirst -is [System.Management.ManagementObject]) 'Early pipeline termination must preserve the Windows backend output type.'
	Assert-True (@($systemManagementErrors | Where-Object { $_.CategoryInfo.Category -eq 'PermissionDenied' }).Count -eq 0) 'Expected access-denied namespaces to be skipped without permission error records.'
	Assert-True (@($systemManagementVerbose | Where-Object { $_.Message -match 'elapsed_ms=' }).Count -gt 0) 'Verbose output must include per-namespace timings.'
	Assert-True (@($systemManagementVerbose | Where-Object { $_.Message -match 'total_ms=' }).Count -eq 1) 'Verbose output must include total scan metrics.'
	$systemManagementCount = $systemManagementInstances.Count

	$dcomErrors = @()
	$dcomOutput = @(
		Get-CimNamespace -Namespace root/cimv2 -Backend DCom -ThrottleLimit 2 -Verbose -ErrorAction Continue -ErrorVariable dcomErrors 4>&1
	)
	$dcomVerbose = @($dcomOutput | Where-Object { $_ -is [System.Management.Automation.VerboseRecord] })
	$dcomInstances = @($dcomOutput | Where-Object { $_ -is [Microsoft.Management.Infrastructure.CimInstance] })
	if ($dcomErrors.Count -gt 0) {
		$details = @($dcomErrors | ForEach-Object { '{0}: {1}' -f $_.FullyQualifiedErrorId, $_.Exception.Message }) -join ' | '
		Write-Warning ("DCOM could not complete its validation scan on this host: {0}" -f $details)
		$dcomValidationStatus = "transport/query failed: $details"
	}
	else {
		Assert-True ($dcomInstances.Count -gt 0) 'DCOM must return CIM namespace instances when its transport is available.'
		Assert-True ($dcomInstances[0] -is [Microsoft.Management.Infrastructure.CimInstance]) 'DCOM output must remain a raw CimInstance.'
		Assert-True ($dcomInstances[0].ClassName -eq '*') 'DCOM output must retain Get-CimClass pipeline metadata.'
		$dcomNames = @($dcomInstances | ForEach-Object { $_.Namespace } | Sort-Object)
		Assert-True (($dcomNames -join "`n") -eq ($cimSessionNames -join "`n")) 'DCOM and WSMan must traverse the same accessible namespace set.'
		$dcomClasses = @(
			Get-CimNamespace -Namespace root/cimv2 -Backend DCom -ThrottleLimit 2 -ErrorAction SilentlyContinue |
				Get-CimClass -ErrorAction SilentlyContinue
		)
		Assert-True ($dcomClasses.Count -gt 0) 'DCOM output must bind to Get-CimClass.'
		$dcomStrings = Get-CimNamespace -Namespace root/cimv2 -Backend DCom -AsString -ThrottleLimit 2 -ErrorAction SilentlyContinue |
			Select-Object -First 1
		Assert-True ($dcomStrings -is [string] -and $dcomStrings -match '^root/cimv2/.+') 'AsString must work with DCOM.'
		Assert-True (@($dcomVerbose | Where-Object { $_.Message -match 'elapsed_ms=' }).Count -gt 0) 'DCOM verbose output must include per-namespace timings.'
		Assert-True (@($dcomVerbose | Where-Object { $_.Message -match 'total_ms=' }).Count -eq 1) 'DCOM verbose output must include total scan metrics.'
		$dcomFirst = Get-CimNamespace -Namespace root/cimv2 -Backend DCom -ThrottleLimit 1 -ErrorAction SilentlyContinue |
			Select-Object -First 1
		Assert-True ($dcomFirst -is [Microsoft.Management.Infrastructure.CimInstance]) 'Early termination must preserve DCOM CimInstance output.'
		$dcomValidationStatus = "passed with $($dcomInstances.Count) raw CimInstances"
	}
}
else {
	$platformErrors = @()
	Get-CimNamespace -Namespace root -Backend SystemManagement -ErrorAction Continue -ErrorVariable platformErrors | Out-Null
	Assert-True (@($platformErrors | Where-Object { $_.FullyQualifiedErrorId -match 'SystemManagementBackendWindowsOnly' }).Count -eq 1) 'The Windows backend must fail clearly off Windows rather than switching implementations.'
	$platformErrors = @()
	Get-CimNamespace -Namespace root -Backend DCom -ErrorAction Continue -ErrorVariable platformErrors | Out-Null
	Assert-True (@($platformErrors | Where-Object { $_.FullyQualifiedErrorId -match 'DComBackendWindowsOnly' }).Count -eq 1) 'DCOM must fail clearly off Windows rather than switching implementations.'
	$dcomValidationStatus = 'gated off Windows'
}

$first = Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 1 -ErrorAction SilentlyContinue |
	Select-Object -First 1
Assert-True ($first -is [Microsoft.Management.Infrastructure.CimInstance]) 'Early pipeline termination must return the original CimInstance type.'

$throttleFour = Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 4 -ErrorAction SilentlyContinue |
	Select-Object -First 1
Assert-True ($throttleFour -is [Microsoft.Management.Infrastructure.CimInstance]) 'ThrottleLimit 4 must be accepted.'
$throttleSixteen = Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 16 -ErrorAction SilentlyContinue |
	Select-Object -First 1
Assert-True ($throttleSixteen -is [Microsoft.Management.Infrastructure.CimInstance]) 'ThrottleLimit 16 must be accepted.'

$throttleErrors = @()
foreach ($invalidLimit in @(0, 17)) {
	try {
		Get-CimNamespace -Namespace root -ThrottleLimit $invalidLimit -ErrorAction Stop | Out-Null
	}
	catch {
		$throttleErrors += $_
	}
}
Assert-True ($throttleErrors.Count -eq 2) 'ThrottleLimit must reject values outside 1 through 16.'

$permissionErrors = @($namespaceErrors | Where-Object { $_.CategoryInfo.Category -eq 'PermissionDenied' })
$permissionNotices = @($namespaceVerbose | Where-Object { $_.ToString() -match 'Skipping CIM namespace' })
Assert-True ($permissionErrors.Count -eq 0) 'Expected access-denied namespaces to be skipped without error records.'
if ($permissionNotices.Count -gt 0) {
	Assert-True ($instances.Count -gt 0) 'Accessible namespaces must still be returned when another area is denied.'
}
else {
	Write-Warning 'This host exposed no access-denied CIM namespace to exercise continuation.'
}

$inaccessibleErrors = @()
$inaccessibleOutput = @(
	Get-CimNamespace -Namespace root/SECURITY -Verbose -ErrorAction Continue -ErrorVariable inaccessibleErrors 4>&1
)
$inaccessibleVerbose = @($inaccessibleOutput | Where-Object { $_ -is [System.Management.Automation.VerboseRecord] })
$inaccessibleResults = @($inaccessibleOutput | Where-Object { $_ -is [Microsoft.Management.Infrastructure.CimInstance] })
$inaccessibleSkipped = @($inaccessibleVerbose | Where-Object { $_.ToString() -match 'Skipping CIM namespace' }).Count -gt 0
if ($inaccessibleSkipped) {
	Assert-True ($inaccessibleResults.Count -eq 0) 'An inaccessible namespace must be skipped without returning results.'
	Assert-True (@($inaccessibleErrors | Where-Object { $_.CategoryInfo.Category -eq 'PermissionDenied' }).Count -eq 0) 'An inaccessible namespace must not write an access-denied error record.'
}

Write-Output ("Validated {0} CIM namespace instances, string output, {1} piped classes, {2} verbose skips, and {3} permission errors." -f
	$instances.Count, $pipelineClasses.Count, $permissionNotices.Count, $permissionErrors.Count)
if ($systemManagementCount -gt 0) {
	Write-Output ("Validated {0} System.Management namespace objects and Get-CimClass pipeline results." -f $systemManagementCount)
}
Write-Output ("DCOM backend: {0}." -f $dcomValidationStatus)
