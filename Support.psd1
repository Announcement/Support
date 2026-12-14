@{
    RootModule = 'bin\Support.dll'
    ModuleVersion = '1.0.0'
    GUID = '78ba4ca0-5d19-4a82-a74d-9864b9f4b241'
    Author = 'Support'
    Description = 'General PowerShell helpers and asynchronous CIM namespace discovery.'
    PowerShellVersion = '5.1'
    CmdletsToExport = @('Expand-Directory', 'Get-CimNamespace')
    FunctionsToExport = @()
    VariablesToExport = @()
    AliasesToExport = @()
    PrivateData = @{
        PSData = @{
            Tags = @('PowerShell', 'CIM', 'Namespace')
        }
    }
}
