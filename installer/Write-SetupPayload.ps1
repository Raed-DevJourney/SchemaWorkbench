[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDirectory,
    [Parameter(Mandatory)] [string] $ManifestPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$wixNamespace = 'http://wixtoolset.org/schemas/v4/wxs'
$componentRegistryKey = 'Software\SchemaWorkbenchSetup'

function Assert-WindowsX64Payload {
    param([string] $Directory)

    $requiredFiles = @(
        'SchemaWorkbench.exe',
        'SchemaWorkbench.runtimeconfig.json',
        'PresentationFramework.dll',
        'coreclr.dll',
        'hostfxr.dll'
    )
    foreach ($fileName in $requiredFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $fileName) -PathType Leaf)) {
            throw "The publish directory is missing $fileName. Publish Schema Workbench as self-contained for win-x64."
        }
    }

    $runtimeConfigPath = Join-Path $Directory 'SchemaWorkbench.runtimeconfig.json'
    $runtimeConfig = Get-Content -LiteralPath $runtimeConfigPath -Raw | ConvertFrom-Json
    $frameworks = $runtimeConfig.runtimeOptions.PSObject.Properties['includedFrameworks']
    if (-not $frameworks -or -not ($frameworks.Value | Where-Object {
        $_.name -eq 'Microsoft.WindowsDesktop.App' -and $_.version -like '11.*'
    })) {
        throw 'The publish must include the .NET 11 Windows Desktop runtime.'
    }

    $executable = Join-Path $Directory 'SchemaWorkbench.exe'
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($executable))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) {
            throw 'SchemaWorkbench.exe has an invalid DOS header.'
        }
        # The DOS header stores the PE offset at byte 0x3C. Its machine field follows the PE signature.
        $reader.BaseStream.Position = 0x3C
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw 'SchemaWorkbench.exe must be a Windows x64 executable.'
        }
    }
    finally {
        $reader.Dispose()
    }
}

function Get-ResourceIdentity {
    param([string] $Key)

    # Windows Installer retains component identities across builds. Normalize for Windows path semantics.
    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha256.ComputeHash([Text.Encoding]::UTF8.GetBytes($Key.ToUpperInvariant()))
        return [BitConverter]::ToString($bytes, 0, 16).Replace('-', '')
    }
    finally {
        $sha256.Dispose()
    }
}

function Add-WixElement {
    param(
        [Xml.XmlElement] $Parent,
        [string] $Name,
        [System.Collections.IDictionary] $Attributes
    )

    $element = $Parent.OwnerDocument.CreateElement($Name, $wixNamespace)
    foreach ($attribute in $Attributes.GetEnumerator()) {
        $element.SetAttribute($attribute.Key, [string] $attribute.Value)
    }
    [void] $Parent.AppendChild($element)
    return $element
}

function Add-PayloadComponent {
    param(
        [Xml.XmlElement] $ComponentGroup,
        [string] $DirectoryId,
        [string] $ResourceKey
    )

    $identity = Get-ResourceIdentity $ResourceKey
    $componentId = "Component_$identity"
    $component = Add-WixElement $ComponentGroup 'Component' ([ordered] @{
        Id = $componentId
        Directory = $DirectoryId
        Guid = [guid]::ParseExact($identity, 'N').ToString('D')
    })

    # Components under a user's profile need HKCU key paths for Windows Installer validation.
    [void] (Add-WixElement $component 'RegistryValue' ([ordered] @{
        Root = 'HKCU'
        Key = $componentRegistryKey
        Name = $componentId
        Type = 'integer'
        Value = 1
        KeyPath = 'yes'
    }))
    return $component
}

$publish = Get-Item -LiteralPath $PublishDirectory
Assert-WindowsX64Payload $publish.FullName
$document = [Xml.XmlDocument]::new()
$root = $document.CreateElement('Wix', $wixNamespace)
[void] $document.AppendChild($root)
$fragment = Add-WixElement $root 'Fragment' @{}
$installFolder = Add-WixElement $fragment 'DirectoryRef' @{ Id = 'INSTALLFOLDER' }
$group = Add-WixElement $fragment 'ComponentGroup' @{ Id = 'ApplicationPayload' }
$directories = @{ $publish.FullName = $installFolder }
$entries = Get-ChildItem -LiteralPath $publish.FullName -Recurse -Force | Sort-Object FullName

foreach ($entry in $entries) {
    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "The publish directory contains a symbolic link or junction: $($entry.FullName)"
    }

    $relativePath = $entry.FullName.Substring($publish.FullName.Length + 1)
    if ($entry.PSIsContainer) {
        $directoryId = 'Directory_' + (Get-ResourceIdentity $relativePath)
        $directories[$entry.FullName] = Add-WixElement $directories[$entry.Parent.FullName] 'Directory' ([ordered] @{
            Id = $directoryId
            Name = $entry.Name
        })
        continue
    }

    $parentId = $directories[$entry.DirectoryName].GetAttribute('Id')
    $component = Add-PayloadComponent $group $parentId "file:$relativePath"
    $fileId = if ($relativePath -eq 'SchemaWorkbench.exe') {
        'ApplicationExecutable'
    } else {
        'File_' + (Get-ResourceIdentity $relativePath)
    }
    [void] (Add-WixElement $component 'File' ([ordered] @{
        Id = $fileId
        Source = $entry.FullName
    }))
}

foreach ($directory in ($directories.Values | Sort-Object { $_.GetAttribute('Id') })) {
    $directoryId = $directory.GetAttribute('Id')
    $component = Add-PayloadComponent $group $directoryId "directory:$directoryId"
    [void] (Add-WixElement $component 'CreateFolder' @{})
    [void] (Add-WixElement $component 'RemoveFolder' ([ordered] @{
        Id = "Remove_$directoryId"
        On = 'uninstall'
    }))
}

$document.Save([IO.Path]::GetFullPath($ManifestPath))
