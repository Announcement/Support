# Support

This repository groups the general `Support` PowerShell helpers with the Windows-specific `SupportWindows` project.

## Projects

- `Support` contains general PowerShell cmdlets.
- `SupportWindows` contains Windows-specific cmdlets, including asynchronous recursive CIM namespace and class inventory.

## Build

```powershell
dotnet build .\Support.slnx
```

On Windows, build and import `SupportWindows` to use the CIM inventory cmdlet:

```powershell
Import-Module .\SupportWindows\bin\Debug\netstandard2.0\SupportWindows.dll
Get-Namespaces -Namespace root
```

`Get-Namespaces` emits each successfully enumerated namespace path and its `CimClass` objects. Namespace and class query failures are reported as non-terminating PowerShell errors, so accessible areas continue to be inventoried. The command uses the current caller's permissions and does not attempt elevation or access-control bypass.
