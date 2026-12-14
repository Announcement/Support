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
$range = $command.Parameters['ThrottleLimit'].Attributes |
	Where-Object { $_ -is [System.Management.Automation.ValidateRangeAttribute] }
Assert-True ($null -ne $range -and $range.MinRange -eq 1 -and $range.MaxRange -eq 4) 'ThrottleLimit must be constrained to 1 through 4.'
$cmdletInstance = [Activator]::CreateInstance($command.ImplementingType)
Assert-True ($cmdletInstance.ThrottleLimit -eq 2) 'ThrottleLimit must default to 2.'

$namespaceErrors = @()
$instances = @(
	Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 2 -ErrorAction Continue -ErrorVariable namespaceErrors
)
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

$first = Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 1 -ErrorAction SilentlyContinue |
	Select-Object -First 1
Assert-True ($first -is [Microsoft.Management.Infrastructure.CimInstance]) 'Early pipeline termination must return the original CimInstance type.'

$throttleFour = Get-CimNamespace -Namespace root/cimv2 -ThrottleLimit 4 -ErrorAction SilentlyContinue |
	Select-Object -First 1
Assert-True ($throttleFour -is [Microsoft.Management.Infrastructure.CimInstance]) 'ThrottleLimit 4 must be accepted.'

$throttleErrors = @()
foreach ($invalidLimit in @(0, 5)) {
	try {
		Get-CimNamespace -Namespace root -ThrottleLimit $invalidLimit -ErrorAction Stop | Out-Null
	}
	catch {
		$throttleErrors += $_
	}
}
Assert-True ($throttleErrors.Count -eq 2) 'ThrottleLimit must reject values outside 1 through 4.'

$permissionErrors = @($namespaceErrors | Where-Object { $_.CategoryInfo.Category -eq 'PermissionDenied' })
if ($permissionErrors.Count -gt 0) {
	Assert-True ($instances.Count -gt 0) 'Accessible namespaces must still be returned when another area is denied.'
}
else {
	Write-Warning 'This host exposed no access-denied CIM namespace to exercise continuation.'
}

Write-Output ("Validated {0} CIM namespace instances, string output, {1} piped CIM classes, and {2} permission errors." -f
	$instances.Count, $pipelineClasses.Count, $permissionErrors.Count)
