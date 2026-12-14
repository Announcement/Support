[CmdletBinding()]
param(
	[string] $Namespace = 'root/cimv2',
	[ValidateRange(1, 16)]
	[int] $ThrottleLimit = 2,
	[ValidateRange(0, 3)]
	[int] $WarmUpIterations = 1,
	[ValidateRange(1, 10)]
	[int] $Repetitions = 3,
	[ValidateSet('CimSession', 'DCom', 'SystemManagement')]
	[string[]] $Backends = @('CimSession', 'DCom', 'SystemManagement')
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '..\Support.psd1') -Force -ErrorAction Stop

function Measure-Backend {
	param(
		[Parameter(Mandatory)]
		[string] $Backend,
		[Parameter(Mandatory)]
		[string] $Phase,
		[Parameter(Mandatory)]
		[int] $Iteration
	)

	$namespaces = [System.Collections.Generic.List[string]]::new()
	$instrumentation = [System.Collections.Generic.List[string]]::new()
	$scanErrors = @()
	$timer = [System.Diagnostics.Stopwatch]::StartNew()
	$firstOutputMilliseconds = $null

	Get-CimNamespace -Namespace $Namespace -Backend $Backend -AsString `
		-ThrottleLimit $ThrottleLimit -Verbose -ErrorAction Continue `
		-ErrorVariable scanErrors 4>&1 |
		ForEach-Object {
			if ($_ -is [System.Management.Automation.VerboseRecord]) {
				$instrumentation.Add($_.Message)
			}
			elseif ($_ -is [string]) {
				if ($null -eq $firstOutputMilliseconds) {
					$firstOutputMilliseconds = $timer.ElapsedMilliseconds
				}
				$namespaces.Add($_)
			}
		}

	$timer.Stop()
	foreach ($message in $instrumentation) {
		Write-Verbose $message
	}

	$accessDenied = @($instrumentation | Where-Object { $_ -match 'status=access-denied' }).Count
	$queryFailures = @($instrumentation | Where-Object { $_ -match 'status=error' }).Count
	$setupFailures = @(
		$scanErrors | Where-Object { $_.FullyQualifiedErrorId -match '(DCom|CimSession)SessionCreationFailed' }
	).Count
	$errorSummary = @(
		$scanErrors | ForEach-Object {
			'{0}: {1}' -f $_.FullyQualifiedErrorId, $_.Exception.Message
		}
	) -join ' | '

	[PSCustomObject]@{
		Phase                   = $Phase
		Backend                 = $Backend
		Iteration               = $Iteration
		Namespace               = $Namespace
		ThrottleLimit           = $ThrottleLimit
		WarmUpIterations        = $WarmUpIterations
		FirstOutputMilliseconds = $firstOutputMilliseconds
		TotalMilliseconds       = $timer.ElapsedMilliseconds
		NamespaceCount          = $namespaces.Count
		AccessDeniedNamespaces  = $accessDenied
		QueryFailures           = $queryFailures
		ErrorCount              = $scanErrors.Count
		SetupFailures           = $setupFailures
		ErrorSummary            = $errorSummary
		Namespaces              = @($namespaces.ToArray())
	}
}

$backends = $Backends
$allRuns = [System.Collections.Generic.List[object]]::new()

foreach ($backend in $backends) {
	for ($iteration = 1; $iteration -le $WarmUpIterations; $iteration++) {
		$allRuns.Add((Measure-Backend -Backend $backend -Phase WarmUp -Iteration $iteration))
	}
}

for ($iteration = 1; $iteration -le $Repetitions; $iteration++) {
	$offset = ($iteration - 1) % $backends.Count
	for ($position = 0; $position -lt $backends.Count; $position++) {
		$backend = $backends[($position + $offset) % $backends.Count]
		$allRuns.Add((Measure-Backend -Backend $backend -Phase Measured -Iteration $iteration))
	}
}

$measuredRuns = @($allRuns | Where-Object { $_.Phase -eq 'Measured' })
$successfulRuns = @($measuredRuns | Where-Object { $_.ErrorCount -eq 0 })
$sameNamespaceSet = $successfulRuns.Count -eq $measuredRuns.Count
if ($successfulRuns.Count -gt 1) {
	$referenceNamespaces = @($successfulRuns[0].Namespaces | Sort-Object)
	foreach ($run in $successfulRuns | Select-Object -Skip 1) {
		$runNamespaces = @($run.Namespaces | Sort-Object)
		if (($referenceNamespaces -join "`n") -ne ($runNamespaces -join "`n")) {
			$sameNamespaceSet = $false
		}
	}
}
else {
	$sameNamespaceSet = $false
}

foreach ($run in $allRuns) {
	[PSCustomObject]@{
		Phase                   = $run.Phase
		Backend                 = $run.Backend
		Iteration               = $run.Iteration
		Namespace               = $run.Namespace
		ThrottleLimit           = $run.ThrottleLimit
		WarmUpIterations        = $run.WarmUpIterations
		FirstOutputMilliseconds = $run.FirstOutputMilliseconds
		TotalMilliseconds       = $run.TotalMilliseconds
		NamespaceCount          = $run.NamespaceCount
		AccessDeniedNamespaces  = $run.AccessDeniedNamespaces
		QueryFailures           = $run.QueryFailures
		ErrorCount              = $run.ErrorCount
		SetupFailures           = $run.SetupFailures
		ErrorSummary            = $run.ErrorSummary
		SameNamespaceSet        = if ($run.Phase -eq 'Measured') { $sameNamespaceSet } else { $null }
	}
}
