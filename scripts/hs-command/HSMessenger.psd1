@{
    RootModule        = 'hs.psm1'
    ModuleVersion     = '1.0.0'
    GUID              = '9f7b4c2d-8e5a-4b1e-9d63-7a2e4c1b5f08'
    Author            = 'HS Messenger Team'
    CompanyName       = 'HS Messenger'
    Copyright         = '(c) HS Messenger. MIT License.'
    Description       = 'HS Messenger PowerShell 7+ CLI module (hs, hs go, hs update, hs repair, hs status, hs uninstall).'
    PowerShellVersion = '7.0'
    FunctionsToExport = @('hs', 'Register-HSCommand', 'Unregister-HSCommand')
    CmdletsToExport   = @()
    VariablesToExport = @()
    AliasesToExport   = @()
}
