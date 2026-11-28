# Verify an MSI's Windows version check, shortcuts, and embedded files.
[CmdletBinding()]
param(
    [string] $PackagePath = (Join-Path $PSScriptRoot '..\installer\bin\Release\SchemaWorkbench-Setup-1.0.3-win-x64.msi'),
    [string] $PublishDirectory = (Join-Path $PSScriptRoot '..\build\publish\win-x64'),
    [string] $WixPath = 'wix.exe'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-PackageRelativePath {
    param([Xml.XmlElement] $File)

    $segments = [Collections.Generic.List[string]]::new()
    $segments.Add($File.GetAttribute('Name'))
    $directory = $File.ParentNode.ParentNode
    while ($directory -is [Xml.XmlElement] -and $directory.GetAttribute('Id') -ne 'INSTALLFOLDER') {
        $segments.Insert(0, $directory.GetAttribute('Name'))
        $directory = $directory.ParentNode
    }
    if ($directory -isnot [Xml.XmlElement]) {
        throw "MSI file $($File.GetAttribute('Id')) is outside INSTALLFOLDER."
    }
    return $segments -join '\'
}

function Test-PackageShortcut {
    param(
        [Xml.XmlElement] $Package,
        [Xml.XmlNamespaceManager] $Namespaces,
        [string] $DirectoryId,
        [string] $ComponentId,
        [string] $ShortcutId
    )

    $component = $Package.SelectSingleNode("w:StandardDirectory[@Id='$DirectoryId']/w:Component[@Id='$ComponentId']", $Namespaces)
    if ($null -eq $component) {
        throw "Shortcut component $ComponentId is not installed under $DirectoryId."
    }

    $shortcut = $component.SelectSingleNode("w:Shortcut[@Id='$ShortcutId']", $Namespaces)
    if ($null -eq $shortcut -or $shortcut.GetAttribute('Directory') -ne $DirectoryId -or
        $shortcut.GetAttribute('WorkingDirectory') -ne 'INSTALLFOLDER' -or
        $shortcut.GetAttribute('Name') -ne 'Schema Workbench' -or
        $shortcut.GetAttribute('Target') -ne '[#ApplicationExecutable]' -or
        $shortcut.GetAttribute('Advertise') -notin @('', 'no')) {
        throw "Shortcut $ShortcutId does not launch SchemaWorkbench.exe from $DirectoryId."
    }

    $keyPath = $component.SelectSingleNode('w:RegistryValue[@KeyPath="yes"]', $Namespaces)
    if ($null -eq $keyPath -or $keyPath.GetAttribute('Root') -ne 'HKCU' -or
        $keyPath.GetAttribute('Key') -ne 'Software\SchemaWorkbenchSetup' -or
        $keyPath.GetAttribute('Name') -ne $ShortcutId) {
        throw "Shortcut $ShortcutId does not have its own HKCU key path."
    }

    if ($null -eq $Package.SelectSingleNode("w:Feature[@Id='Application']/w:ComponentRef[@Id='$ComponentId']", $Namespaces)) {
        throw "Shortcut $ShortcutId is not part of the main application feature."
    }
}

function Test-PackageMetadata {
    param([Xml.XmlDocument] $Document, [Xml.XmlNamespaceManager] $Namespaces)

    $package = $Document.SelectSingleNode('/w:Wix/w:Package', $Namespaces)
    if ($null -eq $package -or $package.GetAttribute('Scope') -ne 'perUser') {
        throw 'Expected a per-user Windows Installer package.'
    }
    $installFolder = $package.SelectSingleNode('w:StandardDirectory[@Id="LocalAppDataFolder"]/w:Directory[@Id="INSTALLFOLDER"]', $Namespaces)
    if ($null -eq $installFolder) {
        throw 'The application is not installed under LocalAppDataFolder.'
    }
    if ($null -eq $installFolder.SelectSingleNode('w:Component/w:File[@Id="ApplicationExecutable" and @Name="SchemaWorkbench.exe"]', $Namespaces)) {
        throw 'ApplicationExecutable does not identify SchemaWorkbench.exe in the application install folder.'
    }

    Test-PackageShortcut $package $Namespaces 'ProgramMenuFolder' 'ApplicationShortcut' 'StartMenuShortcut'
    Test-PackageShortcut $package $Namespaces 'DesktopFolder' 'DesktopShortcut' 'DesktopShortcutLink'
}

function Invoke-MsiMember {
    param(
        [object] $Target,
        [string] $Member,
        [object[]] $Arguments = @(),
        [Reflection.BindingFlags] $Binding = 'InvokeMethod'
    )

    # Windows PowerShell and PowerShell 7 expose these COM members differently.
    $Target.GetType().InvokeMember($Member, $Binding, $null, $Target, $Arguments)
}

function Read-MsiRow {
    param([object] $Database, [string] $Query, [int] $ColumnCount)

    $view = Invoke-MsiMember $Database 'OpenView' @($Query)
    $record = $null
    try {
        [void](Invoke-MsiMember $view 'Execute')
        $record = Invoke-MsiMember $view 'Fetch'
        if ($null -eq $record) {
            throw "Required Windows Installer row was not found: $Query"
        }

        for ($column = 1; $column -le $ColumnCount; $column++) {
            Invoke-MsiMember $record 'StringData' @($column) 'GetProperty'
        }
    }
    finally {
        if ($null -ne $record) {
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record)
        }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
    }
}

function Test-PackageWindowsRequirement {
    param([string] $Path)

    $registryPath = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $condition = 'Installed OR WINDOWSBUILDNUMBER >= 14393'
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $session = $null
    $database = $null

    try {
        # OpenPackage option 1 prevents changes to the computer. Run only the
        # discovery action so the launch check is exercised without installing.
        $session = Invoke-MsiMember $installer 'OpenPackage' @($Path, 1)
        $database = Invoke-MsiMember $session 'Database' @() 'GetProperty'

        $searchQuery = 'SELECT `Signature_` FROM `AppSearch` WHERE `Property` = ''WINDOWSBUILDNUMBER'''
        $searchId = Read-MsiRow $database $searchQuery 1
        if ($searchId -cne 'ActualWindowsBuildSearch') {
            throw 'The Windows build property does not use the expected registry search.'
        }

        $registryQuery = 'SELECT `Root`, `Key`, `Name`, `Type` FROM `RegLocator` WHERE `Signature_` = ''ActualWindowsBuildSearch'''
        $root, $key, $name, $type = Read-MsiRow $database $registryQuery 4
        # RegLocator uses 2 for HKLM, and 18 for a raw value in the 64-bit registry view.
        if ($root -ne '2' -or $key -cne $registryPath -or $name -cne 'CurrentBuildNumber' -or $type -ne '18') {
            throw 'The MSI must read CurrentBuildNumber from the 64-bit machine registry.'
        }

        $secureQuery = 'SELECT `Value` FROM `Property` WHERE `Property` = ''SecureCustomProperties'''
        $secureProperties = (Read-MsiRow $database $secureQuery 1) -split ';'
        if ($secureProperties -cnotcontains 'WINDOWSBUILDNUMBER') {
            throw 'The Windows build property must be available to the execute sequence.'
        }

        $conditionQuery = 'SELECT `Condition` FROM `LaunchCondition` WHERE `Condition` = ''{0}''' -f $condition
        $compiledCondition = Read-MsiRow $database $conditionQuery 1

        foreach ($table in @('InstallUISequence', 'InstallExecuteSequence')) {
            $sequenceQuery = 'SELECT `Sequence` FROM `{0}` WHERE `Action` = ''{{0}}''' -f $table
            $appSearch = [int](Read-MsiRow $database ($sequenceQuery -f 'AppSearch') 1)
            $launchConditions = [int](Read-MsiRow $database ($sequenceQuery -f 'LaunchConditions') 1)
            if ($appSearch -lt 1 -or $appSearch -ge $launchConditions) {
                throw "AppSearch must precede LaunchConditions in $table."
            }
        }

        # A compatibility-reported build of 9600 must not override registry discovery.
        [void](Invoke-MsiMember $session 'Property' @('WindowsBuild', '9600') 'SetProperty')
        [void](Invoke-MsiMember $session 'DoAction' @('AppSearch'))
        $detectedBuild = Invoke-MsiMember $session 'Property' @('WINDOWSBUILDNUMBER') 'GetProperty'
        $actualBuild = Get-ItemPropertyValue -LiteralPath "HKLM:\$registryPath" -Name 'CurrentBuildNumber'
        if ($detectedBuild -cne $actualBuild) {
            throw 'Windows Installer did not discover the real Windows build number.'
        }

        $cases = @(
            @{ Build = '14392'; Installed = ''; Expected = 0 },
            @{ Build = '14393'; Installed = ''; Expected = 1 },
            @{ Build = '26300'; Installed = ''; Expected = 1 },
            @{ Build = ''; Installed = ''; Expected = 0 },
            @{ Build = ''; Installed = '1'; Expected = 1 }
        )

        foreach ($case in $cases) {
            [void](Invoke-MsiMember $session 'Property' @('WINDOWSBUILDNUMBER', $case.Build) 'SetProperty')
            [void](Invoke-MsiMember $session 'Property' @('Installed', $case.Installed) 'SetProperty')
            $result = Invoke-MsiMember $session 'EvaluateCondition' @($compiledCondition)
            if ($result -ne $case.Expected) {
                throw "Unexpected launch condition result $result for build '$($case.Build)' and Installed='$($case.Installed)'."
            }
        }
    }
    finally {
        foreach ($object in @($database, $session, $installer)) {
            if ($null -ne $object) {
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($object)
            }
        }
    }
}

$wix = (Get-Command $WixPath -CommandType Application).Source
$packageFile = (Get-Item -LiteralPath $PackagePath).FullName
$publishPath = (Get-Item -LiteralPath $PublishDirectory).FullName
Test-PackageWindowsRequirement $packageFile

$scratchRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
$scratch = (New-Item -ItemType Directory -Path (Join-Path $scratchRoot ('SchemaWorkbench-MSI-' + [guid]::NewGuid().ToString('N')))).FullName

try {
    $authoringPath = Join-Path $scratch 'Package.wxs'
    $extractionPath = Join-Path $scratch 'Payload'
    & $wix msi decompile -out $authoringPath -x $extractionPath $packageFile
    if ($LASTEXITCODE -ne 0) {
        throw "WiX decompilation failed with exit code $LASTEXITCODE."
    }

    $document = [Xml.XmlDocument]::new()
    $document.Load($authoringPath)
    $namespaces = [Xml.XmlNamespaceManager]::new($document.NameTable)
    $namespaces.AddNamespace('w', 'http://wixtoolset.org/schemas/v4/wxs')
    Test-PackageMetadata $document $namespaces

    $packagedFiles = $document.SelectNodes('//w:File', $namespaces)
    $expectedPaths = @{}
    foreach ($file in (Get-ChildItem -LiteralPath $publishPath -Recurse -File -Force)) {
        $relativePath = $file.FullName.Substring($publishPath.Length + 1)
        $expectedPaths.Add($relativePath, $file.FullName)
    }

    foreach ($file in $packagedFiles) {
        $relativePath = Get-PackageRelativePath $file
        if (-not $expectedPaths.ContainsKey($relativePath)) {
            throw "The MSI contains an unexpected or duplicate file: $relativePath"
        }
        $component = $file.ParentNode
        if ($component.GetAttribute('Bitness') -ne 'always64') {
            throw "The MSI file is not in a 64-bit component: $relativePath"
        }
        $extracted = Join-Path (Join-Path $extractionPath 'File') $file.GetAttribute('Id')
        $actualHash = (Get-FileHash -LiteralPath $extracted -Algorithm SHA256).Hash
        $expectedHash = (Get-FileHash -LiteralPath $expectedPaths[$relativePath] -Algorithm SHA256).Hash
        if ($actualHash -ne $expectedHash) {
            throw "The MSI file does not match the publish: $relativePath"
        }
        $expectedPaths.Remove($relativePath)
    }

    if ($expectedPaths.Count -gt 0) {
        throw "The MSI is missing published files: $($expectedPaths.Keys -join ', ')"
    }
    Write-Output "Verified the Windows build check, per-user Desktop and Start menu shortcuts, and SHA-256 hashes for all $($packagedFiles.Count) published files."
}
finally {
    if ($scratch.StartsWith($scratchRoot, [StringComparison]::OrdinalIgnoreCase) -and $scratch -ne $scratchRoot) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
