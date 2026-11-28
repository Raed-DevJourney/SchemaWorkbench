# Compare an MSI's package metadata and embedded files against the publish directory.
[CmdletBinding()]
param(
    [string] $PackagePath = (Join-Path $PSScriptRoot '..\installer\bin\Release\SchemaWorkbench-Setup-1.0.2-win-x64.msi'),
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

$wix = (Get-Command $WixPath -CommandType Application).Source
$packageFile = (Get-Item -LiteralPath $PackagePath).FullName
$publishPath = (Get-Item -LiteralPath $PublishDirectory).FullName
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
    Write-Output "Verified the per-user Desktop and Start menu shortcuts and SHA-256 hashes for all $($packagedFiles.Count) published files."
}
finally {
    if ($scratch.StartsWith($scratchRoot, [StringComparison]::OrdinalIgnoreCase) -and $scratch -ne $scratchRoot) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
