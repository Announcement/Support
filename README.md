# Support

A single PowerShell module containing `Expand-Directory` and asynchronous recursive CIM namespace discovery.

## Build and import

The project writes the module assembly directly to the shallow `bin` folder:

```powershell
dotnet build .\Support.csproj
Import-Module .\Support.psd1
```

## Get-CimNamespace

By default, `Get-CimNamespace` emits the `CimInstance` objects returned by CIM's `__NAMESPACE` class. It recursively visits accessible namespaces, running a bounded number of namespace queries concurrently. CIM access and management errors are reported as non-terminating PowerShell errors; inaccessible namespaces are not represented as successfully scanned.

```powershell
Get-CimNamespace -Namespace root
Get-CimNamespace -Namespace root -AsString
Get-CimNamespace -Namespace root -ThrottleLimit 4
```

The default `CimInstance` output has two PowerShell extended properties for direct pipeline binding: `Namespace` contains that namespace's fully qualified path, and `ClassName` is `*`. This allows the built-in CIM cmdlet to enumerate classes in each discovered namespace:

```powershell
Get-CimNamespace -Namespace root | Get-CimClass
```

`-AsString` instead emits only fully qualified namespace paths. `-ThrottleLimit` defaults to 2 and accepts values from 1 through 4. The command uses the current caller's permissions and does not attempt elevation or ACL bypass.
